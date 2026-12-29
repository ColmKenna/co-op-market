using CoopMarket.Api.Modules.Members.Data;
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
    DepartureConfirmation confirmation,
    MemberVisibility visibility,
    TimeProvider clock)
{
    public static readonly TimeSpan PauseDuration = TimeSpan.FromDays(90);
    public static readonly TimeSpan WarningLeadTime = TimeSpan.FromDays(14);

    public Task<PauseNotice?> FindPauseAsync(string accountId, CancellationToken cancellationToken) =>
        db.Departures.AsNoTracking()
            .ActivePauses()
            .Where(departure => departure.AccountId == accountId)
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

            return await confirmation.ConfirmAsync(departure, cancellationToken)
                ? DepartureResult.Started
                : DepartureResult.Unfinished;
        }

        if (departure.FinishedAtUtc is null && departure.DeleteAtUtc is not null)
        {
            // Convert an existing 90-day pause directly into immediate deletion.
            DateTimeOffset now = clock.GetUtcNow();
            await db.Departures.OpenPauses()
                .Where(row => row.AccountId == accountId)
                .ExecuteUpdateAsync(
                    update => update.SetProperty(row => row.DeleteAtUtc, (DateTimeOffset?)null)
                        .SetProperty(row => row.StartedAtUtc, now),
                    cancellationToken);
            departure.DeleteAtUtc = null;
            departure.StartedAtUtc = now;
        }

        if (departure.ConfirmedAtUtc is not null)
            return DepartureResult.Started;

        return await confirmation.ConfirmAsync(departure, cancellationToken)
            ? DepartureResult.Started
            : DepartureResult.Unfinished;
    }

    /// <summary>Pauses an account for 90 days, enforcing the same blockers as deletion. Safe to repeat.</summary>
    public async Task<DepartureResult> StartPauseAsync(string accountId, CancellationToken cancellationToken)
    {
        Departure? departure = await db.Departures.AsNoTracking()
            .SingleOrDefaultAsync(earlier => earlier.AccountId == accountId, cancellationToken);
        if (departure is null)
        {
            departure = await TryInsertDepartureAsync(accountId, PauseDuration, cancellationToken);
            if (departure is null)
                return DepartureResult.NoProfile;

            return await confirmation.ConfirmAsync(departure, cancellationToken)
                ? DepartureResult.Started
                : DepartureResult.Unfinished;
        }

        if (departure.DeleteAtUtc is null)
            return DepartureResult.Unfinished;
        if (departure.ConfirmedAtUtc is not null)
            return DepartureResult.Started;

        return await confirmation.ConfirmAsync(departure, cancellationToken)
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
        int deleted = await db.Departures.OpenPauses()
            .Where(row => row.AccountId == accountId && row.DeleteAtUtc > now)
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
            return ReopenResult.NotPaused;

        bool isSuspended = await db.Suspensions.AsNoTracking().Running()
            .AnyAsync(suspension => suspension.MemberId == departure.MemberId, cancellationToken);
        if (!isSuspended)
            await visibility.SetHiddenAsync(departure.MemberId, isHidden: false, cancellationToken);

        return ReopenResult.Reopened;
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
}
