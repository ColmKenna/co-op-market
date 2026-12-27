using CoopMarket.Api.Modules.Catalogue;
using System.Globalization;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Places;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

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
    IListingDirectory listings,
    IMemberExchanges exchanges,
    ICommerceDirectory commerce,
    ICatalogueDirectory catalogue,
    IOrderingDirectory ordering,
    AlertInbox alerts,
    ISignInAccounts accounts,
    IAccountDetails accountDetails,
    IApiEmailSender emailSender,
    IOptions<ApiEmailOptions> emailOptions,
    TimeProvider clock,
    ILogger<Departures> logger)
{
    public static readonly TimeSpan PauseDuration = TimeSpan.FromDays(90);
    public static readonly TimeSpan WarningLeadTime = TimeSpan.FromDays(14);

    private const int DuplicatePrimaryKey = 2627;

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
            if (await db.Members.Where(member => member.AccountId == accountId).Select(member => (Guid?)member.Id)
                    .SingleOrDefaultAsync(cancellationToken) is not { } memberId)
                return DepartureResult.NoProfile;

            departure = new Departure { AccountId = accountId, MemberId = memberId, StartedAtUtc = clock.GetUtcNow() };
            db.Departures.Add(departure);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
            {
                // The same form was sent twice.
            }

            db.ChangeTracker.Clear();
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

        if (await db.Members.Where(member => member.AccountId == accountId).Select(member => (Guid?)member.Id)
                .SingleOrDefaultAsync(cancellationToken) is not { } memberId)
            return DepartureResult.NoProfile;

        DateTimeOffset now = clock.GetUtcNow();
        departure = new Departure
        {
            AccountId = accountId,
            MemberId = memberId,
            StartedAtUtc = now,
            DeleteAtUtc = now + PauseDuration
        };
        db.Departures.Add(departure);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
        {
            // The same form was sent twice.
        }

        db.ChangeTracker.Clear();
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
        {
            await listings.SetHiddenAsync(departure.MemberId, isHidden: false, cancellationToken);
            await commerce.SetHiddenAsync(departure.MemberId, isHidden: false, cancellationToken);
        }

        return ReopenResult.Reopened;
    }

    /// <summary>Sends 14-day warnings, deletes what is due, and forgets what finished a day ago. Failures are logged so the next run tries again.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow(), started = now - WaitsFor, finished = now - KeptFor;
        DateTimeOffset warningCutoff = now + WarningLeadTime;

        await db.Departures.Where(departure => departure.FinishedAtUtc < finished).ExecuteDeleteAsync(cancellationToken);

        if (emailSender.IsConfigured)
        {
            List<Departure> dueWarnings = await db.Departures.AsNoTracking()
                .Where(departure => departure.FinishedAtUtc == null
                                    && departure.ConfirmedAtUtc != null
                                    && departure.DeleteAtUtc != null
                                    && departure.WarningSentAtUtc == null
                                    && departure.DeleteAtUtc <= warningCutoff
                                    && departure.DeleteAtUtc > now)
                .ToListAsync(cancellationToken);
            foreach (Departure departure in dueWarnings)
                await SendWarningAsync(departure, now, cancellationToken);
        }

        // Finish interrupted unconfirmed departures (both pauses and immediate deletions).
        foreach (Departure departure in await db.Departures.AsNoTracking()
                     .Where(departure => departure.FinishedAtUtc == null
                                         && departure.ConfirmedAtUtc == null
                                         && departure.StartedAtUtc <= started)
                     .ToListAsync(cancellationToken))
            try
            {
                if (await ConfirmAsync(departure, cancellationToken) && departure.DeleteAtUtc is null)
                    await EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.Log(
                    now - departure.StartedAtUtc > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be confirmed since {StartedAtUtc}", departure.AccountId, departure.StartedAtUtc);
            }

        // Erase confirmed departures whose due time has arrived.
        foreach (Departure departure in await db.Departures.AsNoTracking()
                     .Where(departure => departure.FinishedAtUtc == null
                                         && departure.ConfirmedAtUtc != null
                                         && ((departure.DeleteAtUtc == null && departure.StartedAtUtc <= started)
                                             || (departure.DeleteAtUtc != null && departure.DeleteAtUtc <= now)))
                     .ToListAsync(cancellationToken))
            try
            {
                await EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                DateTimeOffset dueAt = departure.DeleteAtUtc ?? departure.StartedAtUtc;
                logger.Log(
                    now - dueAt > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be deleted since {DueAtUtc}", departure.AccountId, dueAt);
            }
    }

    private async Task SendWarningAsync(Departure departure, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            AccountDetails details = await accountDetails.GetAsync(departure.AccountId, cancellationToken);
            if (!string.IsNullOrWhiteSpace(details.Email))
            {
                string deleteDate = Ireland.At(departure.DeleteAtUtc!.Value)
                    .ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
                string websiteUrl = emailOptions.Value.WebsiteUrl.TrimEnd('/');
                await emailSender.SendAsync(
                    new ApiEmailMessage(
                        details.Email,
                        "Your paused coop-market account will be deleted soon",
                        $"""
                         Your coop-market account is paused and will be permanently deleted on {deleteDate}.

                         If you want to keep your account, sign in at {websiteUrl} and choose Reopen before that date.

                         If you do nothing, your account and personal data will be permanently deleted on {deleteDate}.
                         """),
                    cancellationToken);
            }

            await db.Departures
                .Where(row => row.AccountId == departure.AccountId
                              && row.WarningSentAtUtc == null
                              && row.FinishedAtUtc == null)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.WarningSentAtUtc, now), cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                error, "Pre-deletion warning email for account {AccountId} failed and will be retried", departure.AccountId);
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
        await listings.SetHiddenAsync(departure.MemberId, isHidden: true, cancellationToken);
        await commerce.SetHiddenAsync(departure.MemberId, isHidden: true, cancellationToken);
        return true;
    }

    /// <summary>Every step is safe to repeat. The account goes last, because the sign-in server then writes to the member that all is done.</summary>
    private async Task EraseAsync(Departure departure, CancellationToken cancellationToken)
    {
        await listings.EraseAsync(departure.MemberId, cancellationToken);
        await exchanges.EraseAsync(departure.MemberId, cancellationToken);
        await ordering.EraseAsync(departure.MemberId, cancellationToken);
        await catalogue.EraseAsync(departure.MemberId, cancellationToken);
        await commerce.EraseAsync(departure.MemberId, cancellationToken);
        await alerts.EraseAsync(departure.MemberId, cancellationToken);
        await EraseProfileAsync(departure.MemberId, cancellationToken);
        await accounts.DeleteAsync(departure.AccountId, cancellationToken);

        DateTimeOffset now = clock.GetUtcNow();
        await db.Departures.Where(done => done.AccountId == departure.AccountId)
            .ExecuteUpdateAsync(update => update.SetProperty(done => done.FinishedAtUtc, now), cancellationToken);
    }

    private async Task EraseProfileAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // Suspensions stay on record, and are kept for a time that starts when they end.
        DateTimeOffset now = clock.GetUtcNow();
        await db.Suspensions.Where(suspension => suspension.MemberId == memberId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(suspension => suspension.EndedAtUtc, suspension => suspension.EndedAtUtc ?? now)
                    .SetProperty(suspension => suspension.MustApply, false),
                cancellationToken);
        await db.EvidencePictures
            .Where(picture => db.Verifications.Any(
                verification => verification.Id == picture.VerificationId && verification.MemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.Verifications.Where(verification => verification.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Vouches.Where(vouch => vouch.AuthorId == memberId || vouch.SubjectId == memberId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Blocks.Where(block => block.BlockerId == memberId || block.BlockedId == memberId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Members.Where(member => member.Id == memberId).ExecuteDeleteAsync(cancellationToken);
    }
}
