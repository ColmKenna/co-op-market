using System.Linq.Expressions;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

internal sealed partial class Requests
{
    public Task CloseForListingAsync(Guid listingId, CancellationToken cancellationToken) =>
        CloseManyAsync(
            now => request => request.ListingId == listingId &&
                              ((request.Status == RequestStatus.Open && request.ExpiresAtUtc > now) ||
                               request.Exchange!.Status == ExchangeStatus.Arranging),
            BatchSize, CloseForDeletedListing, cancellationToken);

    public Task CloseForRemovedListingAsync(Guid listingId, CancellationToken cancellationToken) =>
        CloseManyAsync(
            now => request => request.ListingId == listingId &&
                              ((request.Status == RequestStatus.Open && request.ExpiresAtUtc > now) ||
                               request.Exchange!.Status == ExchangeStatus.Arranging ||
                               request.Exchange.Status == ExchangeStatus.Agreed),
            BatchSize, CloseForModeratedListing, cancellationToken);

    /// <summary>
    ///     Closes everything that a suspended or former member asked for or was asked for, except what changed hands, and
    ///     tells the other members. Safe to repeat.
    /// </summary>
    public Task CloseForUnavailableAsync(Guid memberId, CancellationToken cancellationToken) =>
        CloseManyAsync(
            now => request => (request.SeekerId == memberId || request.SharerId == memberId) &&
                              ((request.Status == RequestStatus.Open && request.ExpiresAtUtc > now) ||
                               request.Exchange!.Status == ExchangeStatus.Arranging ||
                               request.Exchange.Status == ExchangeStatus.Agreed),
            UnavailableBatchSize, request => CloseForUnavailableMember(request, memberId), cancellationToken);

    /// <summary>
    ///     Closes every open request of a member who is leaving in one step, and tells the other members. Someone who
    ///     accepts one at the same moment either comes first, and the member can't leave, or is too late.
    /// </summary>
    /// <returns>Whether nothing is left to finish. Otherwise nothing changed.</returns>
    public async Task<bool> TryCloseForLeavingAsync(Guid memberId, CancellationToken cancellationToken)
    {
        while (true)
        {
            IQueryable<ListingRequest> own = db.Requests.Where(request => request.SeekerId == memberId || request.SharerId == memberId);
            // Read before looking for unfinished exchanges. If one is accepted after this, saving it fails.
            List<ListingRequest> open = await own.Where(request => request.Status == RequestStatus.Open).ToListAsync(cancellationToken);
            if (await own.AnyAsync(
                    request => request.Exchange!.Status == ExchangeStatus.Arranging || request.Exchange.Status == ExchangeStatus.Agreed ||
                               request.Exchange.Status == ExchangeStatus.OnLoan || request.Exchange.OpenClaimId != null,
                    cancellationToken) ||
                await own.Where(request => request.SharerId == memberId).Select(request => request.Exchange!)
                    .AnyAsync(Payouts.IsWaiting, cancellationToken))
            {
                db.ChangeTracker.Clear();
                return false;
            }

            foreach (ListingRequest request in open)
            {
                bool isOwner = request.SharerId == memberId;
                request.Status = isOwner ? RequestStatus.ListingRemoved : RequestStatus.MemberUnavailable;
                Alert(
                    request, request.OtherMember(memberId), isOwner ? AlertKind.ListingRemoved : AlertKind.MemberUnavailable, memberId);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                continue;
            }

            await alerts.DeliverAsync(cancellationToken);
            return true;
        }
    }

    /// <summary>Closes the requests that still wait for an answer, because someone else collected the produce. Safe to repeat.</summary>
    public Task CloseUnansweredAsync(Guid listingId, CancellationToken cancellationToken) =>
        CloseManyAsync(
            now => request => request.ListingId == listingId && request.Status == RequestStatus.Open && request.ExpiresAtUtc > now,
            BatchSize, CloseUnanswered, cancellationToken);

    /// <summary>Closes the requests between two members that nobody accepted yet, without telling the blocked one why. Safe to repeat.</summary>
    public Task CloseForBlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken) =>
        CloseManyAsync(
            now => request => request.Status == RequestStatus.Open && request.ExpiresAtUtc > now &&
                              ((request.SharerId == blockerId && request.SeekerId == blockedId) ||
                               (request.SharerId == blockedId && request.SeekerId == blockerId)),
            BatchSize, request => CloseForBlock(request, blockerId), cancellationToken);

    /// <param name="matching">What to close, given the time. A closed request must no longer match.</param>
    /// <param name="batchSize">How many to load and save together.</param>
    /// <param name="apply">Closes one, or returns false when it no longer applies.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    private async Task CloseManyAsync(
        Func<DateTimeOffset, Expression<Func<ListingRequest, bool>>> matching, int batchSize, Func<ListingRequest, bool> apply,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            List<ListingRequest> batch = await db.Requests.Include(request => request.Exchange)
                .Where(matching(clock.GetUtcNow()))
                .OrderBy(request => request.Id)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                return;

            int saved = await ChangeBatchAsync(batch, apply, cancellationToken);
            if (batch.Count < batchSize || saved == 0)
                return;
        }
    }

    private bool CloseForDeletedListing(ListingRequest request)
    {
        if (request.Exchange is { Status: ExchangeStatus.Arranging } exchange)
            exchange.Close(request.SharerId, reason: null, clock.GetUtcNow());
        else if (IsOpen(request))
            request.Status = RequestStatus.ListingRemoved;
        else
            return false;

        Alert(request, request.SeekerId, AlertKind.ListingRemoved, request.SharerId);
        return true;
    }

    private bool CloseForModeratedListing(ListingRequest request)
    {
        if (request.Exchange is { IsBeforeHandover: true } exchange)
            exchange.Close(memberId: null, reason: null, clock.GetUtcNow());
        else if (IsOpen(request))
            request.Status = RequestStatus.ListingRemoved;
        else
            return false;

        Alert(request, request.SeekerId, AlertKind.ListingTakenDown, actorId: null);
        return true;
    }

    private bool CloseForUnavailableMember(ListingRequest request, Guid memberId)
    {
        if (request.Exchange is { IsBeforeHandover: true } exchange)
        {
            exchange.Close(memberId: null, reason: null, clock.GetUtcNow());
            exchange.WasMemberUnavailable = true;
        }
        else if (IsOpen(request))
            request.Status = RequestStatus.MemberUnavailable;
        else
            return false;

        Alert(request, request.OtherMember(memberId), AlertKind.MemberUnavailable, memberId);
        Alert(request, memberId, kind: null, actorId: null);
        return true;
    }

    private bool CloseForBlock(ListingRequest request, Guid blockerId)
    {
        if (!IsOpen(request))
            return false;

        if (request.SharerId == blockerId)
        {
            // To the blocked member it looks like any other no.
            request.Status = RequestStatus.Declined;
            Alert(request, request.SeekerId, AlertKind.RequestDeclined, blockerId);
        }
        else
        {
            request.Status = RequestStatus.MemberUnavailable;
            Alert(request, blockerId, kind: null, actorId: null);
        }

        return true;
    }

    private bool CloseUnanswered(ListingRequest request)
    {
        if (!IsOpen(request))
            return false;

        request.Status = RequestStatus.ListingClosed;
        Alert(request, request.SeekerId, AlertKind.ListingClosed, request.SharerId);
        return true;
    }
}
