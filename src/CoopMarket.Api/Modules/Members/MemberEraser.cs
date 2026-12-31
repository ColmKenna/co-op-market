using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Erases a departing member's data across every module and finally deletes their sign-in account.</summary>
internal sealed class MemberEraser(
    MembersDbContext db,
    IListingDirectory listings,
    IProjectDirectory projects,
    IMemberExchanges exchanges,
    IOrderingDirectory ordering,
    ICatalogueDirectory catalogue,
    ICommerceDirectory commerce,
    AlertInbox alerts,
    ISignInAccounts accounts,
    TimeProvider clock)
{
    /// <summary>Every step is safe to repeat. The account goes last, because the sign-in server then writes to the member that all is done.</summary>
    public async Task EraseAsync(Departure departure, CancellationToken cancellationToken)
    {
        await listings.EraseAsync(departure.MemberId, cancellationToken);
        await projects.EraseAsync(departure.MemberId, cancellationToken);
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
