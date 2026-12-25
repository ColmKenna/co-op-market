using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

internal sealed partial class Requests
{
    public async Task CloseForListingAsync(Guid listingId, CancellationToken cancellationToken)
    {
        List<Guid> open = await db.Requests
            .Where(request => request.ListingId == listingId &&
                              (request.Status == RequestStatus.Open || request.Exchange!.Status == ExchangeStatus.Arranging))
            .Select(request => request.Id).ToListAsync(cancellationToken);
        await CloseManyAsync(open, CloseForDeletedListing, cancellationToken);
    }

    public async Task CloseForRemovedListingAsync(Guid listingId, CancellationToken cancellationToken)
    {
        List<Guid> open = await db.Requests
            .Where(request => request.ListingId == listingId &&
                              (request.Status == RequestStatus.Open || request.Exchange!.Status == ExchangeStatus.Arranging ||
                               request.Exchange.Status == ExchangeStatus.Agreed))
            .Select(request => request.Id).ToListAsync(cancellationToken);
        await CloseManyAsync(open, CloseForModeratedListing, cancellationToken);
    }

    /// <summary>
    ///     Closes everything that a suspended or former member asked for or was asked for, except what changed hands, and
    ///     tells the other members. Safe to repeat.
    /// </summary>
    public async Task CloseForUnavailableAsync(Guid memberId, CancellationToken cancellationToken)
    {
        List<Guid> open = await db.Requests
            .Where(request => (request.SeekerId == memberId || request.SharerId == memberId) &&
                              (request.Status == RequestStatus.Open || request.Exchange!.Status == ExchangeStatus.Arranging ||
                               request.Exchange.Status == ExchangeStatus.Agreed))
            .Select(request => request.Id).ToListAsync(cancellationToken);
        await CloseManyAsync(open, request => CloseForUnavailableMember(request, memberId), cancellationToken);
    }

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
                    cancellationToken))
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
    public async Task CloseUnansweredAsync(Guid listingId, CancellationToken cancellationToken)
    {
        List<Guid> open = await db.Requests
            .Where(request => request.ListingId == listingId && request.Status == RequestStatus.Open)
            .Select(request => request.Id).ToListAsync(cancellationToken);
        await CloseManyAsync(open, CloseUnanswered, cancellationToken);
    }

    private async Task CloseManyAsync(List<Guid> requestIds, Func<ListingRequest, bool> apply, CancellationToken cancellationToken)
    {
        foreach (Guid id in requestIds)
            await ChangeAsync(id, apply, cancellationToken);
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

    private bool CloseUnanswered(ListingRequest request)
    {
        if (!IsOpen(request))
            return false;

        request.Status = RequestStatus.ListingClosed;
        Alert(request, request.SeekerId, AlertKind.ListingClosed, request.SharerId);
        return true;
    }
}
