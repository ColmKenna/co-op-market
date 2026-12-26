using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

internal enum DepartureResult
{
    /// <summary>Everything will be deleted. Also the answer when that had started before.</summary>
    Started,

    /// <summary>Something isn't finished with another member, so nothing changed.</summary>
    Unfinished,

    NoProfile
}

/// <summary>Deletes the accounts of members who ask for it, together with their data in every module.</summary>
internal sealed class Departures(
    MembersDbContext db, IListingDirectory listings, IMemberExchanges exchanges, ICommerceDirectory commerce,
    AlertInbox alerts, ISignInAccounts accounts, TimeProvider clock, ILogger<Departures> logger)
{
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

    /// <summary>Starts deleting an account, unless something isn't finished. Safe to repeat.</summary>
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

        return departure.ConfirmedAtUtc is not null || await ConfirmAsync(departure, cancellationToken)
            ? DepartureResult.Started
            : DepartureResult.Unfinished;
    }

    /// <summary>Deletes what is waiting, and forgets what finished a day ago. A failure is only logged, because the next run tries again.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow(), started = now - WaitsFor, finished = now - KeptFor;
        await db.Departures.Where(departure => departure.FinishedAtUtc < finished).ExecuteDeleteAsync(cancellationToken);
        foreach (Departure departure in await db.Departures.AsNoTracking()
                     .Where(departure => departure.FinishedAtUtc == null && departure.StartedAtUtc <= started)
                     .ToListAsync(cancellationToken))
            try
            {
                // Unless the check was interrupted, it is confirmed by now.
                if (departure.ConfirmedAtUtc is not null || await ConfirmAsync(departure, cancellationToken))
                    await EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.Log(
                    now - departure.StartedAtUtc > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be deleted since {StartedAtUtc}", departure.AccountId, departure.StartedAtUtc);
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
        if (!await exchanges.TryLeaveAsync(departure.MemberId, cancellationToken))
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
