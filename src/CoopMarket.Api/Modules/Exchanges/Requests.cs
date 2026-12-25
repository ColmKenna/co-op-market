using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

internal sealed class Requests(ExchangesDbContext db, AlertSender<ExchangesDbContext> alerts, TimeProvider clock) : IOpenRequests
{
    internal const int BatchSize = 200;

    private const int DuplicatePrimaryKey = 2627;
    private const int DuplicateIndexKey = 2601;
    private const int MaxListed = 100;
    private const int UnavailableBatchSize = 100;

    private static readonly TimeSpan Extension = TimeSpan.FromDays(7);

    public Task<ListingRequest?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Requests.AsNoTracking().SingleOrDefaultAsync(request => request.Id == id, cancellationToken);

    /// <summary>The requests a member made or received that are open, or accepted and not ended since, newest first.</summary>
    /// <param name="memberId">Either of the two members.</param>
    /// <param name="listingId">Only for this listing, or null for all.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public Task<List<ListingRequest>> FindCurrentAsync(Guid memberId, Guid? listingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        return db.Requests.AsNoTracking().Include(request => request.Exchange)
            .Where(request => (request.SeekerId == memberId || request.SharerId == memberId) &&
                              (listingId == null || request.ListingId == listingId) &&
                              ((request.Status == RequestStatus.Accepted && (request.Exchange!.Status == ExchangeStatus.Arranging ||
                                                                              request.Exchange.Status == ExchangeStatus.Agreed ||
                                                                              request.Exchange.Status == ExchangeStatus.OnLoan)) ||
                               (request.Status == RequestStatus.Open && request.ExpiresAtUtc > now)))
            .OrderByDescending(request => request.CreatedAtUtc).Take(MaxListed).ToListAsync(cancellationToken);
    }

    public Task<List<Guid>> FindSeekersAsync(Guid listingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        return db.Requests
            .Where(request => request.ListingId == listingId && request.Status == RequestStatus.Open && request.ExpiresAtUtc > now)
            .Select(request => request.SeekerId).ToListAsync(cancellationToken);
    }

    /// <returns>Whether the request exists now. It doesn't when the member already has an open one for the listing.</returns>
    public async Task<bool> SendAsync(ListingRequest request, CancellationToken cancellationToken)
    {
        db.Requests.Add(request);
        Alert(request, request.SharerId, AlertKind.RequestReceived, request.SeekerId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (IsDuplicate(error))
        {
            // The same form may have been sent twice.
            db.ChangeTracker.Clear();
            return await db.Requests.AnyAsync(
                sent => sent.Id == request.Id && sent.SeekerId == request.SeekerId && sent.ListingId == request.ListingId,
                cancellationToken);
        }

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <returns>Whether the answer counts. It doesn't when the request is no longer open.</returns>
    public Task<bool> AnswerAsync(Guid id, bool accept, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            request =>
            {
                if (!IsOpen(request))
                    return false;

                request.Status = accept ? RequestStatus.Accepted : RequestStatus.Declined;
                if (accept)
                    request.Exchange = new Exchange { Id = request.Id };
                Alert(request, request.SeekerId, accept ? AlertKind.RequestAccepted : AlertKind.RequestDeclined, request.SharerId);
                return true;
            },
            cancellationToken);

    /// <summary>Keeps the request open for another week.</summary>
    /// <returns>Whether it was extended. It can't be before the reminder, or when it is no longer open.</returns>
    public Task<bool> ExtendAsync(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            request =>
            {
                if (!IsOpen(request) || request.RemindAtUtc is not null)
                    return false;

                DateTimeOffset previous = request.ExpiresAtUtc;
                request.ExpiresAtUtc += Extension;
                request.RemindAtUtc = ListingRequest.ReminderFor(previous, request.ExpiresAtUtc);
                Alert(request, request.SeekerId, kind: null, actorId: null);
                return true;
            },
            cancellationToken);

    public Task CloseForListingAsync(Guid listingId, CancellationToken cancellationToken) =>
        CloseForListingAsync(listingId, isRemovedByModerator: false, cancellationToken);

    public Task CloseForRemovedListingAsync(Guid listingId, CancellationToken cancellationToken) =>
        CloseForListingAsync(listingId, isRemovedByModerator: true, cancellationToken);

    private async Task CloseForListingAsync(Guid listingId, bool isRemovedByModerator, CancellationToken cancellationToken)
    {
        while (true)
        {
            DateTimeOffset now = clock.GetUtcNow();
            List<ListingRequest> batch = await db.Requests.Include(request => request.Exchange)
                .Where(request => request.ListingId == listingId &&
                                  ((request.Status == RequestStatus.Open && request.ExpiresAtUtc > now) ||
                                   request.Exchange!.Status == ExchangeStatus.Arranging ||
                                   (isRemovedByModerator && request.Exchange.Status == ExchangeStatus.Agreed)))
                .OrderBy(request => request.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                return;

            int saved = await ChangeBatchAsync(
                batch,
                request =>
                {
                    if (isRemovedByModerator && request.Exchange is { IsBeforeHandover: true })
                        request.Exchange.Close(memberId: null, reason: null, clock.GetUtcNow());
                    else if (request.Exchange is { Status: ExchangeStatus.Arranging } exchange)
                        exchange.Close(request.SharerId, reason: null, clock.GetUtcNow());
                    else if (IsOpen(request))
                        request.Status = RequestStatus.ListingRemoved;
                    else
                        return false;

                    if (isRemovedByModerator)
                        Alert(request, request.SeekerId, AlertKind.ListingTakenDown, actorId: null);
                    else
                        Alert(request, request.SeekerId, AlertKind.ListingRemoved, request.SharerId);
                    return true;
                },
                cancellationToken);
            if (batch.Count < BatchSize || saved == 0)
                return;
        }
    }

    /// <summary>
    ///     Closes everything that a suspended or former member asked for or was asked for, except what changed hands, and
    ///     tells the other members. Safe to repeat.
    /// </summary>
    public async Task CloseForUnavailableAsync(Guid memberId, CancellationToken cancellationToken)
    {
        while (true)
        {
            DateTimeOffset now = clock.GetUtcNow();
            List<ListingRequest> batch = await db.Requests.Include(request => request.Exchange)
                .Where(request => (request.SeekerId == memberId || request.SharerId == memberId) &&
                                  ((request.Status == RequestStatus.Open && request.ExpiresAtUtc > now) ||
                                   request.Exchange!.Status == ExchangeStatus.Arranging ||
                                   request.Exchange.Status == ExchangeStatus.Agreed))
                .OrderBy(request => request.Id)
                .Take(UnavailableBatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                return;

            int saved = await ChangeBatchAsync(
                batch,
                request =>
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
                },
                cancellationToken);
            if (batch.Count < UnavailableBatchSize || saved == 0)
                return;
        }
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
                               request.Exchange.Status == ExchangeStatus.OnLoan,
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
        while (true)
        {
            DateTimeOffset now = clock.GetUtcNow();
            List<ListingRequest> batch = await db.Requests
                .Where(request => request.ListingId == listingId && request.Status == RequestStatus.Open && request.ExpiresAtUtc > now)
                .OrderBy(request => request.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                return;

            int saved = await ChangeBatchAsync(
                batch,
                request =>
                {
                    if (!IsOpen(request))
                        return false;

                    request.Status = RequestStatus.ListingClosed;
                    Alert(request, request.SeekerId, AlertKind.ListingClosed, request.SharerId);
                    return true;
                },
                cancellationToken);
            if (batch.Count < BatchSize || saved == 0)
                return;
        }
    }

    /// <summary>
    ///     Closes the requests whose time is up, reminds members whose requests are about to close, and delivers any
    ///     alerts that are still waiting.
    /// </summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        List<ListingRequest> due = await db.Requests
            .Where(request => request.Status == RequestStatus.Open && (request.ExpiresAtUtc <= now || request.RemindAtUtc <= now))
            .OrderBy(request => request.ExpiresAtUtc)
            .ThenBy(request => request.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        int saved = await ChangeBatchAsync(
            due,
            request =>
            {
                if (request.Status != RequestStatus.Open)
                    return false;

                if (request.ExpiresAtUtc <= now)
                {
                    request.Status = RequestStatus.Expired;
                    Alert(request, request.SeekerId, AlertKind.RequestExpired, actorId: null);
                    return true;
                }

                if (request.RemindAtUtc is null || request.RemindAtUtc > now)
                    return false;

                request.RemindAtUtc = null;
                Alert(request, request.SeekerId, AlertKind.RequestExpiring, actorId: null);
                return true;
            },
            cancellationToken);

        if (saved == 0)
            await alerts.DeliverAsync(cancellationToken);
    }

    private static bool IsDuplicate(DbUpdateException error) =>
        error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey };

    private bool IsOpen(ListingRequest request) => request.StatusAt(clock.GetUtcNow()) == RequestStatus.Open;

    /// <summary>Saves a change together with its alert.</summary>
    /// <param name="id">The request.</param>
    /// <param name="change">Makes the change, or returns false when it no longer applies.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it was saved.</returns>
    private async Task<bool> ChangeAsync(Guid id, Func<ListingRequest, bool> change, CancellationToken cancellationToken)
    {
        if (!await ChangeWithoutDeliveryAsync(id, change, cancellationToken))
            return false;

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    internal async Task<int> ChangeBatchAsync(
        IReadOnlyList<ListingRequest> batch, Func<ListingRequest, bool> change, CancellationToken cancellationToken)
    {
        int changed = 0;
        foreach (ListingRequest request in batch)
        {
            if (change(request))
                changed++;
        }

        if (changed == 0)
        {
            db.ChangeTracker.Clear();
            return 0;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            await alerts.DeliverAsync(cancellationToken);
            return changed;
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || IsDuplicate(error))
        {
            db.ChangeTracker.Clear();
            int saved = 0;
            foreach (Guid id in batch.Select(request => request.Id))
            {
                if (await ChangeWithoutDeliveryAsync(id, change, cancellationToken))
                    saved++;
            }

            if (saved > 0)
                await alerts.DeliverAsync(cancellationToken);
            return saved;
        }
    }

    private async Task<bool> ChangeWithoutDeliveryAsync(Guid id, Func<ListingRequest, bool> change, CancellationToken cancellationToken)
    {
        ListingRequest? request = await db.Requests.Include(request => request.Exchange).SingleOrDefaultAsync(
            request => request.Id == id, cancellationToken);
        if (request is null || !change(request))
            return false;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || IsDuplicate(error))
        {
            // Someone else changed it first, so nothing was saved, not even the alert. Two acceptances at once
            // both add the exchange, which only one can.
            db.ChangeTracker.Clear();
            return false;
        }

        return true;
    }

    private void Alert(ListingRequest request, Guid memberId, AlertKind? kind, Guid? actorId) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId,
            Kind = kind,
            SubjectId = request.Id,
            Title = request.ListingTitle,
            ActorId = actorId,
            CreatedAtUtc = clock.GetUtcNow()
        });
}
