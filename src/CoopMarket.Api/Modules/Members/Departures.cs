using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

internal enum DepartureResult
{
    /// <summary>Everything will be paused or deleted. Also the answer when that had started before.</summary>
    Started,

    /// <summary>Something isn't finished with another member, or deletion already started, so nothing changed.</summary>
    Unfinished,

    NoProfile
}

internal enum ReopenResult
{
    Reopened,
    NotPaused
}

internal sealed record PauseNotice(DateTimeOffset StartedAtUtc, DateTimeOffset DeleteAtUtc);

/// <summary>Pauses or deletes the accounts of members who ask for it, together with their data in every module.</summary>
internal sealed class Departures(
    MembersDbContext db,
    IMemberExchanges exchanges,
    IOrderingDirectory ordering,
    MemberVisibility visibility,
    DepartureWarningSender warnings,
    MemberEraser eraser,
    TimeProvider clock,
    ILogger<Departures> logger)
{
    public static readonly TimeSpan PauseDuration = TimeSpan.FromDays(90);
    public static readonly TimeSpan WarningLeadTime = TimeSpan.FromDays(14);

    /// <summary>
    ///     How long to wait before anything is deleted. Whatever was sent at the same moment has arrived by then, and the
    ///     member has been signed out.
    /// </summary>
    private static readonly TimeSpan WaitsFor = TimeSpan.FromMinutes(1);

    /// <summary>After this long, someone has to look into it.</summary>
    private static readonly TimeSpan LateAfter = TimeSpan.FromDays(1);

    /// <summary>How long a finished one is kept, so that an access token from before can't create a new profile.</summary>
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

    public Task<PauseNotice?> FindPauseAsync(string accountId, CancellationToken cancellationToken) =>
        db.Departures.AsNoTracking()
            .Where(departure => departure.AccountId == accountId
                                && departure.ConfirmedAtUtc != null
                                && departure.FinishedAtUtc == null
                                && departure.DeleteAtUtc != null)
            .Select(departure => new PauseNotice(departure.StartedAtUtc, departure.DeleteAtUtc!.Value))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Starts deleting an account immediately (or converts a paused account to immediate deletion), unless something isn't finished. Safe to repeat.</summary>
    public async Task<DepartureResult> StartAsync(string accountId, CancellationToken cancellationToken)
    {
        Departure? departure = await db.Departures.AsNoTracking()
            .SingleOrDefaultAsync(earlier => earlier.AccountId == accountId, cancellationToken);
        if (departure is null)
        {
            departure = await TryInsertDepartureAsync(accountId, pauseDuration: null, cancellationToken);
            if (departure is null)
                return DepartureResult.NoProfile;
        }
        else if (departure.FinishedAtUtc is null && departure.DeleteAtUtc is not null)
        {
            // Convert an existing 90-day pause directly into immediate deletion.
            DateTimeOffset now = clock.GetUtcNow();
            await db.Departures
                .Where(row => row.AccountId == accountId && row.FinishedAtUtc == null && row.DeleteAtUtc != null)
                .ExecuteUpdateAsync(
                    update => update.SetProperty(row => row.DeleteAtUtc, (DateTimeOffset?)null)
                        .SetProperty(row => row.StartedAtUtc, now),
                    cancellationToken);
            departure.DeleteAtUtc = null;
            departure.StartedAtUtc = now;
        }

        return departure.ConfirmedAtUtc is not null || await ConfirmAsync(departure, cancellationToken)
            ? DepartureResult.Started
            : DepartureResult.Unfinished;
    }

    /// <summary>Pauses an account for 90 days, enforcing the same blockers as deletion. Safe to repeat.</summary>
    public async Task<DepartureResult> StartPauseAsync(string accountId, CancellationToken cancellationToken)
    {
        Departure? departure = await db.Departures.AsNoTracking()
            .SingleOrDefaultAsync(earlier => earlier.AccountId == accountId, cancellationToken);
        if (departure is not null)
        {
            if (departure.DeleteAtUtc is null)
                return DepartureResult.Unfinished;

            return departure.ConfirmedAtUtc is not null || await ConfirmAsync(departure, cancellationToken)
                ? DepartureResult.Started
                : DepartureResult.Unfinished;
        }

        departure = await TryInsertDepartureAsync(accountId, PauseDuration, cancellationToken);
        if (departure is null)
            return DepartureResult.NoProfile;

        return await ConfirmAsync(departure, cancellationToken)
            ? DepartureResult.Started
            : DepartureResult.Unfinished;
    }

    /// <summary>Reopens a paused account before its 90-day deletion date and restores visibility if not suspended.</summary>
    public async Task<ReopenResult> ReopenAsync(string accountId, CancellationToken cancellationToken)
    {
        Departure? departure = await db.Departures.AsNoTracking()
            .SingleOrDefaultAsync(earlier => earlier.AccountId == accountId, cancellationToken);
        if (departure is null || departure.FinishedAtUtc is not null || departure.DeleteAtUtc is null)
            return ReopenResult.NotPaused;

        DateTimeOffset now = clock.GetUtcNow();
        int deleted = await db.Departures
            .Where(row => row.AccountId == accountId
                          && row.FinishedAtUtc == null
                          && row.DeleteAtUtc != null
                          && row.DeleteAtUtc > now)
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
            return ReopenResult.NotPaused;

        bool isSuspended = await db.Suspensions.AsNoTracking()
            .AnyAsync(suspension => suspension.MemberId == departure.MemberId && suspension.EndedAtUtc == null, cancellationToken);
        if (!isSuspended)
            await visibility.SetHiddenAsync(departure.MemberId, isHidden: false, cancellationToken);

        return ReopenResult.Reopened;
    }

    /// <summary>Sends 14-day warnings, deletes what is due, and forgets what finished a day ago. Failures are logged so the next run tries again.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset started = now - WaitsFor;

        await PurgeFinishedAsync(now - KeptFor, cancellationToken);
        await SendDueWarningsAsync(now, now + WarningLeadTime, cancellationToken);
        await ConfirmInterruptedAsync(now, started, cancellationToken);
        await EraseDueAsync(now, started, cancellationToken);
    }

    private async Task<Departure?> TryInsertDepartureAsync(
        string accountId, TimeSpan? pauseDuration, CancellationToken cancellationToken)
    {
        if (await db.Members.Where(member => member.AccountId == accountId).Select(member => (Guid?)member.Id)
                .SingleOrDefaultAsync(cancellationToken) is not { } memberId)
            return null;

        DateTimeOffset now = clock.GetUtcNow();
        Departure departure = new()
        {
            AccountId = accountId,
            MemberId = memberId,
            StartedAtUtc = now,
            DeleteAtUtc = pauseDuration is { } duration ? now + duration : null
        };
        db.Departures.Add(departure);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // The same form was sent twice.
        }

        db.ChangeTracker.Clear();
        return departure;
    }

    private Task PurgeFinishedAsync(DateTimeOffset finishedBefore, CancellationToken cancellationToken) =>
        db.Departures.Where(departure => departure.FinishedAtUtc < finishedBefore)
            .ExecuteDeleteAsync(cancellationToken);

    private async Task SendDueWarningsAsync(
        DateTimeOffset now, DateTimeOffset warningCutoff, CancellationToken cancellationToken)
    {
        if (!warnings.IsConfigured)
            return;

        List<Departure> dueWarnings = await db.Departures.AsNoTracking()
            .Where(departure => departure.FinishedAtUtc == null
                                && departure.ConfirmedAtUtc != null
                                && departure.DeleteAtUtc != null
                                && departure.WarningSentAtUtc == null
                                && departure.DeleteAtUtc <= warningCutoff
                                && departure.DeleteAtUtc > now)
            .ToListAsync(cancellationToken);
        foreach (Departure departure in dueWarnings)
            await warnings.SendWarningAsync(departure, now, cancellationToken);
    }

    private async Task ConfirmInterruptedAsync(
        DateTimeOffset now, DateTimeOffset startedBefore, CancellationToken cancellationToken)
    {
        // Finish interrupted unconfirmed departures (both pauses and immediate deletions).
        List<Departure> unconfirmed = await db.Departures.AsNoTracking()
            .Where(departure => departure.FinishedAtUtc == null
                                && departure.ConfirmedAtUtc == null
                                && departure.StartedAtUtc <= startedBefore)
            .ToListAsync(cancellationToken);
        foreach (Departure departure in unconfirmed)
            try
            {
                if (await ConfirmAsync(departure, cancellationToken) && departure.DeleteAtUtc is null)
                    await eraser.EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.Log(
                    now - departure.StartedAtUtc > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be confirmed since {StartedAtUtc}", departure.AccountId, departure.StartedAtUtc);
            }
    }

    private async Task EraseDueAsync(
        DateTimeOffset now, DateTimeOffset startedBefore, CancellationToken cancellationToken)
    {
        // Erase confirmed departures whose due time has arrived.
        List<Departure> due = await db.Departures.AsNoTracking()
            .Where(departure => departure.FinishedAtUtc == null
                                && departure.ConfirmedAtUtc != null
                                && ((departure.DeleteAtUtc == null && departure.StartedAtUtc <= startedBefore)
                                    || (departure.DeleteAtUtc != null && departure.DeleteAtUtc <= now)))
            .ToListAsync(cancellationToken);
        foreach (Departure departure in due)
            try
            {
                await eraser.EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                DateTimeOffset dueAt = departure.DeleteAtUtc ?? departure.StartedAtUtc;
                logger.Log(
                    now - dueAt > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be deleted since {DueAtUtc}", departure.AccountId, dueAt);
            }
    }

    /// <summary>
    ///     Withdraws the member's open requests if nothing else is unfinished, and otherwise lets the member carry on. The
    ///     departure is saved before, so the member can't start anything new meanwhile.
    /// </summary>
    private async Task<bool> ConfirmAsync(Departure departure, CancellationToken cancellationToken)
    {
        IQueryable<Departure> unconfirmed = db.Departures.Where(
            waiting => waiting.AccountId == departure.AccountId && waiting.ConfirmedAtUtc == null);
        // Ask about orders first, because exchanges withdraw what is still waiting once nothing else is unfinished.
        if (await ordering.HasUnfinishedAsync(departure.MemberId, cancellationToken) ||
            !await exchanges.TryLeaveAsync(departure.MemberId, cancellationToken))
        {
            await unconfirmed.ExecuteDeleteAsync(cancellationToken);
            return false;
        }

        DateTimeOffset now = clock.GetUtcNow();
        await unconfirmed.ExecuteUpdateAsync(
            update => update.SetProperty(waiting => waiting.ConfirmedAtUtc, now), cancellationToken);
        await visibility.SetHiddenAsync(departure.MemberId, isHidden: true, cancellationToken);
        return true;
    }
}
