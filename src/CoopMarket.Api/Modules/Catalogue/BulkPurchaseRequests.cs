using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record EligibleSeller(Guid BusinessId, CommerceRole SellerRole, Guid OwnerMemberId);

internal sealed record BulkPurchaseRequestSummary(
    Guid Id,
    int CombinedQuantity,
    int MemberCount,
    string Scope,
    decimal? TargetPrice,
    DateTimeOffset SentAtUtc,
    DateOnly ResponseDeadline,
    int Round,
    bool NoOffersPrompted,
    int TargetedSellerCount,
    int PendingSellerCount,
    int RespondedSellerCount,
    int DeclinedSellerCount,
    int NoResponseSellerCount);

internal sealed record SellerOfferView(
    Guid Id,
    decimal UnitPrice,
    int MinQuantity,
    int MaxQuantity,
    string DeliveryTimeline,
    DateOnly ExpiryDate,
    string? Notes,
    int Revision,
    DateTimeOffset SubmittedAtUtc,
    DateTimeOffset UpdatedAtUtc);

internal sealed record GroupOfferSummary(
    Guid Id,
    Guid BusinessId,
    string SellerName,
    CommerceRole SellerRole,
    decimal UnitPrice,
    int MinQuantity,
    int MaxQuantity,
    string DeliveryTimeline,
    DateOnly ExpiryDate,
    string? Notes,
    int Revision,
    DateTimeOffset UpdatedAtUtc,
    bool? MeetsTargetPrice,
    decimal? SellerRating = null,
    int SellerRatingCount = 0,
    decimal? EstimatedIndividualCost = null,
    int? VoteCount = null,
    bool IsWinningOffer = false);

internal sealed record GroupVotingSummary(
    bool VotingOpen,
    bool IsSingleOfferReview,
    DateTimeOffset? VotingClosesAtUtc,
    Guid? WinningOfferId,
    Guid? MyVoteOfferId,
    bool? MyVoteAccepted,
    string TieBreakerRule,
    bool CanOpenVotingEarly);

internal sealed record VoteOfferInput(Guid OfferId, bool? Accept = null);

internal sealed record SubmitGroupOfferInput(
    decimal UnitPrice,
    int MinQuantity,
    int MaxQuantity,
    string? DeliveryTimeline,
    DateOnly? ExpiryDate,
    string? Notes = null)
{
    internal Dictionary<string, string[]> Validate(DateOnly today)
    {
        Dictionary<string, string[]> errors = [];
        if (!BulkPurchaseRequests.IsValidPrice(UnitPrice))
            errors["unitPrice"] = ["Enter a positive euro unit price with up to two decimal places."];
        if (MinQuantity is < 1 or > BulkPurchaseRequests.MaxQuantity)
            errors["minQuantity"] = [$"Enter a minimum quantity from 1 to {BulkPurchaseRequests.MaxQuantity:N0}."];
        if (MaxQuantity is < 1 or > BulkPurchaseRequests.MaxQuantity || MaxQuantity < MinQuantity)
            errors["maxQuantity"] = ["Enter a maximum quantity greater than or equal to the minimum quantity."];
        if (string.IsNullOrWhiteSpace(DeliveryTimeline) || DeliveryTimeline.Trim().Length > SellerGroupOffer.DeliveryTimelineLimit)
            errors["deliveryTimeline"] = [$"Enter a delivery timeline of up to {SellerGroupOffer.DeliveryTimelineLimit} characters."];
        if (ExpiryDate is null || ExpiryDate < today || ExpiryDate > today.AddDays(180))
            errors["expiryDate"] = ["Choose an offer expiry date from today up to 180 days away."];
        if (Notes?.Trim().Length > SellerGroupOffer.NotesLimit)
            errors["notes"] = [$"Use up to {SellerGroupOffer.NotesLimit:N0} characters for notes."];
        return errors;
    }
}

internal sealed record DeclineGroupRequestInput(string? Reason = null);

internal sealed record ConfirmCommitmentInput(
    int Quantity,
    string? RecipientName,
    string? Phone,
    string? Line1,
    string? Line2,
    string? Town,
    string? County,
    string? Postcode)
{
    internal Dictionary<string, string[]> Validate()
    {
        Dictionary<string, string[]> errors = [];
        if (Quantity is < 1 or > BulkPurchaseRequests.MaxQuantity)
            errors["quantity"] = [$"Enter a quantity from 1 to {BulkPurchaseRequests.MaxQuantity:N0}."];
        Require(RecipientName, "recipientName", "Enter the recipient name.", BuyingGroupCommitment.NameLimit);
        if (string.IsNullOrWhiteSpace(Phone) || !PhoneNumber.IsValid(Phone.Trim()))
            errors["phone"] = [PhoneNumber.Error];
        Require(Line1, "line1", "Enter the first line of the delivery address.", BuyingGroupCommitment.LineLimit);
        Limit(Line2, "line2", BuyingGroupCommitment.LineLimit);
        Require(Town, "town", "Enter the town or village.", BuyingGroupCommitment.LineLimit);
        if (County is null || !DeliveryEndpoints.Counties.Contains(County))
            errors["county"] = ["Choose a valid county."];
        Limit(Postcode, "postcode", BuyingGroupCommitment.PostcodeLimit);
        return errors;

        void Require(string? value, string key, string message, int limit)
        {
            if (string.IsNullOrWhiteSpace(value))
                errors[key] = [message];
            else
                Limit(value, key, limit);
        }

        void Limit(string? value, string key, int limit)
        {
            if (value?.Trim().Length > limit)
                errors[key] = [$"Use up to {limit} characters."];
        }
    }
}

internal sealed record ShortfallDecisionInput(string? Decision);

internal sealed record GroupCommitmentSummary(
    string Status,
    int Quantity,
    decimal UnitPrice,
    decimal TotalAmount,
    int OfferMinQuantity,
    int OfferMaxQuantity,
    int CommittedTotalQuantity,
    int ConfirmedCount,
    int PendingCount,
    int ExcludedCount,
    DateTimeOffset? DeadlineUtc,
    bool WindowOpen,
    bool MoqShortfallDetected,
    string SellerShortfallDecision,
    string GroupShortfallDecision,
    string? RecipientName,
    string? Phone,
    string? AddressLine1,
    string? AddressLine2,
    string? Town,
    string? County,
    string? Postcode,
    string? PaymentInvoiceReference,
    DateTimeOffset? ConfirmedAtUtc);

internal sealed record SellerGroupRequestSummary(
    Guid RequestId,
    Guid GroupId,
    string GroupName,
    string Focus,
    Guid CategoryId,
    Guid? ProductId,
    int CombinedQuantity,
    int MemberCount,
    string Scope,
    decimal? TargetPrice,
    DateOnly ResponseDeadline,
    DateTimeOffset SentAtUtc,
    string Status,
    int CurrentInventory = 0,
    bool CanRespond = false,
    SellerOfferView? Offer = null,
    bool MoqShortfallDetected = false,
    int CommittedQuantity = 0,
    string SellerShortfallDecision = "None",
    string GroupShortfallDecision = "None");

internal sealed class BulkPurchaseRequests(
    CatalogueDbContext db,
    ICommerceDirectory commerce,
    IOrderingDirectory ordering,
    CategoryTreeCache tree,
    TimeProvider clock,
    ILogger<BulkPurchaseRequests> logger)
{
    internal const int MaxQuantity = 100_000;
    internal const int ResponseWindowDays = 7;
    private const int DeadlineBatchSize = 200;

    internal static bool IsValidPrice(decimal amount) =>
        amount is > 0 and <= 9999999999.99m && decimal.Round(amount, 2) == amount;

    internal async Task<EligibleSeller[]> FindEligibleSellersAsync(
        Guid categoryId, Guid? productId, CancellationToken token)
    {
        var categories = await tree.GetAsync(db, categoryId, token);
        HashSet<(Guid BusinessId, CommerceRole SellerRole)> candidates = [];

        if (productId is { } pid)
        {
            var product = await db.Products.AsNoTracking()
                .Where(p => p.Id == pid)
                .Select(p => new { p.BusinessId, p.SellerRole, p.CategoryId, p.State })
                .SingleOrDefaultAsync(token);
            Guid subcategoryId = product?.CategoryId ?? categoryId;
            if (!categories.ContainsKey(subcategoryId))
                categories = await tree.GetAsync(db, subcategoryId, token);

            Guid[] subcategoryIds = DescendantIds(categories, subcategoryId);
            var peers = await BuyerCatalogue.Published(db)
                .Where(p => subcategoryIds.Contains(p.CategoryId))
                .Select(p => new { p.BusinessId, p.SellerRole })
                .Distinct()
                .ToArrayAsync(token);
            foreach (var peer in peers)
                candidates.Add((peer.BusinessId, peer.SellerRole));
            if (product is { State: ProductState.Active })
                candidates.Add((product.BusinessId, product.SellerRole));
        }
        else
        {
            Guid[] categoryIds = DescendantIds(categories, categoryId);
            var peers = await BuyerCatalogue.Published(db)
                .Where(p => categoryIds.Contains(p.CategoryId))
                .Select(p => new { p.BusinessId, p.SellerRole })
                .Distinct()
                .ToArrayAsync(token);
            foreach (var peer in peers)
                candidates.Add((peer.BusinessId, peer.SellerRole));
        }

        if (candidates.Count == 0)
            return [];

        Guid[] businessIds = [.. candidates.Select(c => c.BusinessId).Distinct()];
        List<VisibleSeller> visible = await commerce.VisibleSellersAsync(businessIds, token);
        if (visible.Count == 0)
            return [];

        Guid[] visibleBusinessIds = [.. visible.Select(v => v.Id).Distinct()];
        Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync(visibleBusinessIds, token);
        HashSet<(Guid Id, CommerceRole Role)> visibleKeys = [.. visible.Select(v => (v.Id, v.Role))];

        return [.. candidates
            .Where(c => visibleKeys.Contains(c) && owners.ContainsKey(c.BusinessId))
            .Select(c => new EligibleSeller(c.BusinessId, c.SellerRole, owners[c.BusinessId]))
            .OrderBy(s => s.BusinessId)
            .ThenBy(s => s.SellerRole)];
    }

    internal async Task<Dictionary<Guid, Guid>> FindOwnersForExistingTargetsAsync(
        Guid groupId, CancellationToken token)
    {
        Guid[] businessIds = await db.BulkPurchaseRequestTargets.AsNoTracking()
            .Where(t => t.Request.GroupId == groupId && t.Status == BulkPurchaseTargetStatus.NoResponse)
            .Select(t => t.BusinessId)
            .Distinct()
            .ToArrayAsync(token);
        return businessIds.Length == 0 ? [] : await commerce.FindOwnersAsync(businessIds, token);
    }

    internal static BulkPurchaseRequest StageDispatch(
        CatalogueDbContext db,
        BuyingGroup group,
        int memberCount,
        int combinedQuantity,
        EligibleSeller[] sellers,
        TimeProvider clock,
        bool early)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateOnly responseDeadline = Ireland.Day(now).AddDays(ResponseWindowDays);
        var request = new BulkPurchaseRequest
        {
            Id = Guid.NewGuid(),
            GroupId = group.Id,
            CombinedQuantity = combinedQuantity,
            MemberCount = memberCount,
            Scope = group.Scope,
            TargetPrice = group.TargetPrice,
            Round = 1,
            SentAtUtc = now,
            ResponseDeadline = responseDeadline,
            NoOffersPrompted = false
        };
        foreach (EligibleSeller seller in sellers)
        {
            request.Targets.Add(new BulkPurchaseRequestTarget
            {
                RequestId = request.Id,
                BusinessId = seller.BusinessId,
                SellerRole = seller.SellerRole,
                Status = BulkPurchaseTargetStatus.Pending
            });
        }
        db.BulkPurchaseRequests.Add(request);

        foreach (Guid ownerId in sellers.Select(s => s.OwnerMemberId).Distinct())
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = ownerId,
                Kind = AlertKind.BulkPurchaseRequestReceived,
                SubjectId = request.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }

        string units = combinedQuantity == 1 ? "unit" : "units";
        string sellerWord = sellers.Length == 1 ? "seller" : "sellers";
        string message = early
            ? $"The group organiser started negotiations early with {memberCount} members. A bulk purchase request for {combinedQuantity} {units} was sent to {sellers.Length} eligible {sellerWord} (response deadline {responseDeadline:d MMM yyyy})."
            : $"The membership target was reached. Negotiations have started and a bulk purchase request for {combinedQuantity} {units} was sent to {sellers.Length} eligible {sellerWord} (response deadline {responseDeadline:d MMM yyyy}).";
        GroupFeed.Record(db, group.Id, message, clock);
        return request;
    }

    internal const string TieBreakerRule = "Ties are automatically broken in favour of the offer with the lowest unit price.";
    internal const int MultiOfferVotingHours = 72;
    internal const int SingleOfferReviewHours = 48;

    internal static void StageReopen(
        CatalogueDbContext db,
        BuyingGroup group,
        BulkPurchaseRequest request,
        int extendDays,
        decimal? targetPrice,
        bool clearTargetPrice,
        EligibleSeller[] eligibleSellers,
        IReadOnlyDictionary<Guid, Guid> existingTargetOwners,
        TimeProvider clock)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateOnly responseDeadline = Ireland.Day(now).AddDays(extendDays);
        decimal? previousPrice = request.TargetPrice;

        if (clearTargetPrice)
        {
            group.TargetPrice = null;
            request.TargetPrice = null;
        }
        else if (targetPrice.HasValue)
        {
            group.TargetPrice = targetPrice;
            request.TargetPrice = targetPrice;
        }

        request.ResponseDeadline = responseDeadline;
        request.SentAtUtc = now;
        request.DeadlineCheckedAtUtc = null;
        request.NoOffersPrompted = false;
        request.VotingOpenedAtUtc = null;
        request.VotingClosesAtUtc = null;
        request.VotingFinalisedAtUtc = null;
        request.IsSingleOfferReview = false;
        request.WinningOfferId = null;
        request.Round++;

        HashSet<Guid> ownersToAlert = [];
        HashSet<(Guid BusinessId, CommerceRole SellerRole)> existingKeys = [];
        foreach (BulkPurchaseRequestTarget target in request.Targets)
        {
            existingKeys.Add((target.BusinessId, target.SellerRole));
            if (target.Status == BulkPurchaseTargetStatus.NoResponse)
            {
                target.Status = BulkPurchaseTargetStatus.Pending;
                target.UpdatedAtUtc = null;
                if (existingTargetOwners.TryGetValue(target.BusinessId, out Guid ownerId))
                    ownersToAlert.Add(ownerId);
            }
        }

        foreach (EligibleSeller seller in eligibleSellers)
        {
            if (existingKeys.Add((seller.BusinessId, seller.SellerRole)))
            {
                request.Targets.Add(new BulkPurchaseRequestTarget
                {
                    RequestId = request.Id,
                    BusinessId = seller.BusinessId,
                    SellerRole = seller.SellerRole,
                    Status = BulkPurchaseTargetStatus.Pending
                });
                ownersToAlert.Add(seller.OwnerMemberId);
            }
        }

        foreach (Guid ownerId in ownersToAlert)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = ownerId,
                Kind = AlertKind.BulkPurchaseRequestReceived,
                SubjectId = request.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }

        string priceNote = clearTargetPrice && previousPrice.HasValue
            ? " Target price removed."
            : targetPrice.HasValue && targetPrice != previousPrice
                ? $" Target price updated to €{targetPrice.Value:0.00}."
                : "";
        GroupFeed.Record(
            db,
            group.Id,
            $"The bulk purchase request was reopened until {responseDeadline:d MMM yyyy}.{priceNote}",
            clock);
    }

    internal async Task CheckDeadlinesAsync(CancellationToken token)
    {
        DateOnly today = Ireland.Today(clock);
        try
        {
            Guid[] groupIds = await db.BulkPurchaseRequests.AsNoTracking()
                .Where(r => r.DeadlineCheckedAtUtc == null &&
                            r.ResponseDeadline < today &&
                            r.Group.Status == BuyingGroupStatus.Negotiating)
                .OrderBy(r => r.ResponseDeadline)
                .ThenBy(r => r.Id)
                .Select(r => r.GroupId)
                .Take(DeadlineBatchSize)
                .ToArrayAsync(token);

            foreach (Guid groupId in groupIds)
            {
                token.ThrowIfCancellationRequested();
                await CheckSingleDeadlineAsync(groupId, today, token);
            }

            await CheckVotingDeadlinesAsync(token);
            await CheckCommitmentDeadlinesAsync(token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(error, "Bulk purchase request deadlines will be checked again next minute");
        }
    }

    internal async Task CheckCommitmentDeadlinesAsync(CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        Guid[] groupIds = await db.BulkPurchaseRequests.AsNoTracking()
            .Where(r => r.CommitmentFinalisedAtUtc == null &&
                        r.CommitmentDeadlineUtc != null &&
                        r.CommitmentDeadlineUtc <= now &&
                        r.Group.Status == BuyingGroupStatus.Committed)
            .OrderBy(r => r.CommitmentDeadlineUtc)
            .ThenBy(r => r.Id)
            .Select(r => r.GroupId)
            .Take(DeadlineBatchSize)
            .ToArrayAsync(token);

        foreach (Guid groupId in groupIds)
        {
            token.ThrowIfCancellationRequested();
            await FinaliseCommitmentsSingleAsync(groupId, token);
        }
    }

    private async Task FinaliseCommitmentsSingleAsync(Guid groupId, CancellationToken token)
    {
        Guid? createdOrderId = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {groupId}")
                .SingleOrDefaultAsync(token);
            if (group is not { Status: BuyingGroupStatus.Committed })
                return;

            var request = await db.BulkPurchaseRequests
                .Include(r => r.Offers)
                .Include(r => r.Commitments)
                .SingleOrDefaultAsync(r => r.GroupId == groupId, token);
            DateTimeOffset now = clock.GetUtcNow();
            if (request is not { CommitmentFinalisedAtUtc: null, CommitmentDeadlineUtc: { } deadline } || deadline > now)
                return;

            var members = await db.BuyingGroupMembers.Where(m => m.GroupId == groupId).ToDictionaryAsync(m => m.MemberId, token);
            foreach (BuyingGroupCommitment commitment in request.Commitments)
            {
                if (commitment.Status == CommitmentStatus.Pending)
                {
                    commitment.Status = CommitmentStatus.Excluded;
                    commitment.ExcludedAtUtc = now;
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = commitment.MemberId,
                        Kind = AlertKind.GroupCommitmentExcluded,
                        SubjectId = group.Id,
                        Title = group.Name,
                        CreatedAtUtc = now
                    });
                }
                if (members.TryGetValue(commitment.MemberId, out BuyingGroupMember? member) &&
                    member.PendingAction == BuyingGroupAction.Confirm)
                {
                    member.PendingAction = null;
                    member.ActionDueOn = null;
                }
            }

            request.CommitmentFinalisedAtUtc = now;
            SellerGroupOffer? winner = request.Offers.FirstOrDefault(o => o.Id == request.WinningOfferId);
            var confirmed = request.Commitments.Where(c => c.Status == CommitmentStatus.Confirmed).ToArray();
            int committedQty = confirmed.Sum(c => c.Quantity);

            if (winner is not null && committedQty < winner.MinQuantity)
            {
                request.MoqShortfallDetected = true;
                GroupFeed.Record(
                    db,
                    group.Id,
                    $"Commitment window closed with {committedQty} committed units, below the seller's minimum order quantity of {winner.MinQuantity}. Both the group and seller can choose to honour the lower volume, renegotiate terms, or withdraw.",
                    clock);
                foreach (BuyingGroupCommitment commitment in confirmed)
                {
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = commitment.MemberId,
                        Kind = AlertKind.GroupMoqShortfall,
                        SubjectId = group.Id,
                        Title = group.Name,
                        CreatedAtUtc = now
                    });
                }
                Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync([winner.BusinessId], token);
                if (owners.TryGetValue(winner.BusinessId, out Guid sellerOwner))
                {
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = sellerOwner,
                        Kind = AlertKind.GroupMoqShortfallSeller,
                        SubjectId = request.Id,
                        Title = group.Name,
                        CreatedAtUtc = now
                    });
                }
            }
            else
            {
                GroupFeed.Record(
                    db,
                    group.Id,
                    $"Commitment window closed with {confirmed.Length} committed {(confirmed.Length == 1 ? "member" : "members")} ({committedQty} total units).",
                    clock);
                if (winner is not null && confirmed.Length > 0)
                {
                    GroupOrder? created = await GroupOrderFulfilment.StageCreateOrderAsync(db, group, request, winner, commerce, clock, token);
                    createdOrderId = created?.Id;
                }
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });
        if (createdOrderId is { } orderId)
            await GroupOrderFulfilment.EnsureInvoicesCreatedAsync(db, ordering, orderId, token);
    }

    internal async Task CheckVotingDeadlinesAsync(CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        Guid[] groupIds = await db.BulkPurchaseRequests.AsNoTracking()
            .Where(r => r.VotingFinalisedAtUtc == null &&
                        r.VotingClosesAtUtc != null &&
                        r.VotingClosesAtUtc <= now &&
                        r.Group.Status == BuyingGroupStatus.Negotiating)
            .OrderBy(r => r.VotingClosesAtUtc)
            .ThenBy(r => r.Id)
            .Select(r => r.GroupId)
            .Take(DeadlineBatchSize)
            .ToArrayAsync(token);

        foreach (Guid groupId in groupIds)
        {
            token.ThrowIfCancellationRequested();
            await FinaliseVotingSingleAsync(groupId, token);
        }
    }

    private Task FinaliseVotingSingleAsync(Guid groupId, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {groupId}")
                .SingleOrDefaultAsync(token);
            if (group is not { Status: BuyingGroupStatus.Negotiating })
                return;

            var request = await db.BulkPurchaseRequests
                .Include(r => r.Offers)
                .Include(r => r.Votes)
                .SingleOrDefaultAsync(r => r.GroupId == groupId, token);
            DateTimeOffset now = clock.GetUtcNow();
            if (request is not { VotingFinalisedAtUtc: null, VotingClosesAtUtc: { } closesAt } || closesAt > now)
                return;

            var members = await db.BuyingGroupMembers.Where(m => m.GroupId == groupId).ToListAsync(token);
            foreach (BuyingGroupMember member in members)
            {
                member.PendingAction = null;
                member.ActionDueOn = null;
            }

            request.VotingFinalisedAtUtc = now;
            if (request.IsSingleOfferReview)
            {
                SellerGroupOffer? single = request.Offers.FirstOrDefault();
                int acceptedCount = request.Votes.Count(v => v.Accepted == true && (single is null || v.OfferId == single.Id));
                if (single is null || acceptedCount == 0)
                {
                    request.NoOffersPrompted = true;
                    GroupFeed.Record(
                        db,
                        group.Id,
                        "No members accepted the offer within the 48-hour review window. The organiser can extend the deadline, adjust the target price, or dissolve the group.",
                        clock);
                    foreach (BuyingGroupMember member in members)
                    {
                        db.OutgoingAlerts.Add(new OutgoingAlert
                        {
                            MemberId = member.MemberId,
                            Kind = AlertKind.BulkPurchaseNoOffers,
                            SubjectId = group.Id,
                            Title = group.Name,
                            CreatedAtUtc = now
                        });
                    }
                }
                else
                {
                    single.IsWinningOffer = true;
                    single.FinalVoteCount = acceptedCount;
                    request.WinningOfferId = single.Id;
                    group.Status = BuyingGroupStatus.Committed;
                    GroupFeed.Record(
                        db,
                        group.Id,
                        $"Offer of €{single.UnitPrice:0.00} per unit was accepted by {acceptedCount} {(acceptedCount == 1 ? "member" : "members")}.",
                        clock);
                    QueueOfferSelectedAlerts(db, members, group, now);
                    HashSet<Guid> acceptedMembers = [.. request.Votes
                        .Where(v => v.Accepted == true && v.OfferId == single.Id)
                        .Select(v => v.MemberId)];
                    StageCommitments(db, group, request, single, members.Where(m => acceptedMembers.Contains(m.MemberId)), now);
                }
            }
            else if (request.Offers.Count > 0)
            {
                var tally = request.Votes.GroupBy(v => v.OfferId).ToDictionary(g => g.Key, g => g.Count());
                foreach (SellerGroupOffer offer in request.Offers)
                    offer.FinalVoteCount = tally.GetValueOrDefault(offer.Id);

                int topVotes = request.Offers.Max(o => o.FinalVoteCount);
                bool tied = request.Offers.Count(o => o.FinalVoteCount == topVotes) > 1;
                SellerGroupOffer winner = request.Offers
                    .OrderByDescending(o => o.FinalVoteCount)
                    .ThenBy(o => o.UnitPrice)
                    .ThenBy(o => o.Id)
                    .First();
                winner.IsWinningOffer = true;
                request.WinningOfferId = winner.Id;
                group.Status = BuyingGroupStatus.Committed;
                string tieNote = tied ? " Tie broken in favour of the lowest unit price." : "";
                GroupFeed.Record(
                    db,
                    group.Id,
                    $"Voting closed. Winning offer: €{winner.UnitPrice:0.00} per unit ({winner.FinalVoteCount} {(winner.FinalVoteCount == 1 ? "vote" : "votes")}).{tieNote}",
                    clock);
                QueueOfferSelectedAlerts(db, members, group, now);
                StageCommitments(db, group, request, winner, members, now);
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });

    internal const int CommitmentWindowDays = 5;

    internal static void StageCommitments(
        CatalogueDbContext db,
        BuyingGroup group,
        BulkPurchaseRequest request,
        SellerGroupOffer winner,
        IEnumerable<BuyingGroupMember> participants,
        DateTimeOffset now)
    {
        DateTimeOffset deadline = now.AddDays(CommitmentWindowDays);
        request.CommitmentOpensAtUtc = now;
        request.CommitmentDeadlineUtc = deadline;
        request.CommitmentFinalisedAtUtc = null;
        request.MoqShortfallDetected = false;
        request.SellerShortfallDecision = ShortfallDecision.None;
        request.GroupShortfallDecision = ShortfallDecision.None;
        DateOnly dueOn = Ireland.Day(deadline);

        foreach (BuyingGroupMember member in participants)
        {
            int qty = Math.Max(1, member.Quantity);
            db.BuyingGroupCommitments.Add(new BuyingGroupCommitment
            {
                RequestId = request.Id,
                MemberId = member.MemberId,
                Status = CommitmentStatus.Pending,
                Quantity = qty,
                UnitPrice = winner.UnitPrice,
                TotalAmount = decimal.Round(qty * winner.UnitPrice, 2)
            });
            member.PendingAction = BuyingGroupAction.Confirm;
            member.ActionDueOn = dueOn;
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = member.MemberId,
                Kind = AlertKind.GroupCommitmentRequested,
                SubjectId = group.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }
    }

    internal static async Task<GroupOrder?> ApplyShortfallDecisionAsync(
        CatalogueDbContext db,
        BuyingGroup group,
        BulkPurchaseRequest request,
        SellerGroupOffer winner,
        ShortfallDecision decision,
        bool isSeller,
        TimeProvider clock,
        ICommerceDirectory commerce,
        CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if (isSeller)
            request.SellerShortfallDecision = decision;
        else
            request.GroupShortfallDecision = decision;

        int committedQty = request.Commitments
            .Where(c => c.Status == CommitmentStatus.Confirmed)
            .Sum(c => c.Quantity);
        var confirmedMemberIds = request.Commitments
            .Where(c => c.Status == CommitmentStatus.Confirmed)
            .Select(c => c.MemberId)
            .ToArray();

        if (decision == ShortfallDecision.Withdraw)
        {
            foreach (BuyingGroupCommitment c in request.Commitments)
                if (c.Status is CommitmentStatus.Pending or CommitmentStatus.Confirmed)
                    c.Status = CommitmentStatus.Withdrawn;
            request.MoqShortfallDetected = false;
            group.Status = BuyingGroupStatus.Dissolved;
            group.ClosedAtUtc = now;
            GroupFeed.Record(
                db,
                group.Id,
                $"{(isSeller ? "The seller" : "The group organiser")} withdrew after the MOQ shortfall. No penalty applies.",
                clock);
            foreach (Guid memberId in confirmedMemberIds)
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = memberId,
                    Kind = AlertKind.BuyingGroupDissolved,
                    SubjectId = group.Id,
                    Title = group.Name,
                    CreatedAtUtc = now
                });
            }
        }
        else if (decision == ShortfallDecision.Renegotiate)
        {
            request.MoqShortfallDetected = false;
            request.ResponseDeadline = Ireland.Day(now).AddDays(ResponseWindowDays);
            request.SentAtUtc = now;
            request.DeadlineCheckedAtUtc = null;
            request.VotingOpenedAtUtc = null;
            request.VotingClosesAtUtc = null;
            request.VotingFinalisedAtUtc = null;
            request.WinningOfferId = null;
            request.CommitmentOpensAtUtc = null;
            request.CommitmentDeadlineUtc = null;
            request.CommitmentFinalisedAtUtc = null;
            group.Status = BuyingGroupStatus.Negotiating;
            winner.IsWinningOffer = false;
            GroupFeed.Record(
                db,
                group.Id,
                $"{(isSeller ? "The seller" : "The group organiser")} requested renegotiation following the MOQ shortfall.",
                clock);
            Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync([winner.BusinessId], token);
            if (owners.TryGetValue(winner.BusinessId, out Guid sellerOwner))
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = sellerOwner,
                    Kind = AlertKind.BulkPurchaseRequestReceived,
                    SubjectId = request.Id,
                    Title = group.Name,
                    CreatedAtUtc = now
                });
            }
        }
        else if (decision == ShortfallDecision.HonourLowerVolume && isSeller)
        {
            winner.MinQuantity = Math.Max(1, committedQty);
            request.MoqShortfallDetected = false;
            GroupFeed.Record(
                db,
                group.Id,
                $"The seller agreed to honour the offer at the lower volume of {committedQty} units.",
                clock);
            return await GroupOrderFulfilment.StageCreateOrderAsync(db, group, request, winner, commerce, clock, token);
        }
        else if (decision == ShortfallDecision.HonourLowerVolume)
        {
            GroupFeed.Record(
                db,
                group.Id,
                $"The group requested to proceed at the lower volume of {committedQty} units (awaiting seller confirmation).",
                clock);
        }
        return null;
    }

    internal static async Task<IResult> SellerShortfallDecisionAsync(
        Guid requestId,
        ShortfallDecisionInput input,
        HttpContext context,
        SellerCatalogues catalogues,
        CatalogueDbContext db,
        ICommerceDirectory commerce,
        IOrderingDirectory ordering,
        AlertSender<CatalogueDbContext> alerts,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { } business } catalogue)
            return Results.Forbid();
        if (!Enum.TryParse<ShortfallDecision>(input.Decision, ignoreCase: true, out ShortfallDecision decision) ||
            decision == ShortfallDecision.None)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["decision"] = ["Choose HonourLowerVolume, Renegotiate, or Withdraw."]
            });
        }

        Guid? groupId = await db.BulkPurchaseRequests.AsNoTracking()
            .Where(r => r.Id == requestId)
            .Select(r => (Guid?)r.GroupId)
            .SingleOrDefaultAsync(token);
        if (groupId is not { } gid)
            return Results.NotFound();

        CommerceRole sellerRole = catalogue.SellerRole;
        Guid? createdOrderId = null;
        IResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {gid}")
                .SingleOrDefaultAsync(token);
            if (group is not { Status: BuyingGroupStatus.Committed })
                return Results.Conflict();

            var request = await db.BulkPurchaseRequests
                .Include(r => r.Offers)
                .Include(r => r.Commitments)
                .SingleOrDefaultAsync(r => r.Id == requestId, token);
            SellerGroupOffer? winner = request?.Offers.FirstOrDefault(o =>
                o.Id == request.WinningOfferId && o.BusinessId == business.Id && o.SellerRole == sellerRole);
            if (request is null || winner is null)
                return Results.Forbid();
            if (!request.MoqShortfallDetected)
                return Results.Conflict();

            GroupOrder? created = await ApplyShortfallDecisionAsync(db, group, request, winner, decision, isSeller: true, clock, commerce, token);
            createdOrderId = created?.Id;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
        {
            if (createdOrderId is { } orderId)
                await GroupOrderFulfilment.EnsureInvoicesCreatedAsync(db, ordering, orderId, token);
            await alerts.DeliverAsync(token);
        }
        return result;
    }

    private static void QueueOfferSelectedAlerts(
        CatalogueDbContext db, IEnumerable<BuyingGroupMember> members, BuyingGroup group, DateTimeOffset now)
    {
        foreach (BuyingGroupMember member in members)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = member.MemberId,
                Kind = AlertKind.GroupOfferSelected,
                SubjectId = group.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }
    }

    internal static async Task OpenVotingAsync(
        CatalogueDbContext db,
        BuyingGroup group,
        BulkPurchaseRequest request,
        bool isSingleOffer,
        TimeProvider clock,
        CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset closesAt = now.AddHours(isSingleOffer ? SingleOfferReviewHours : MultiOfferVotingHours);
        request.IsSingleOfferReview = isSingleOffer;
        request.VotingOpenedAtUtc = now;
        request.VotingClosesAtUtc = closesAt;
        request.VotingFinalisedAtUtc = null;
        request.WinningOfferId = null;

        DateOnly dueOn = Ireland.Day(closesAt);
        var members = await db.BuyingGroupMembers.Where(m => m.GroupId == group.Id).ToListAsync(token);
        foreach (BuyingGroupMember member in members)
        {
            member.PendingAction = BuyingGroupAction.Vote;
            member.ActionDueOn = dueOn;
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = member.MemberId,
                Kind = AlertKind.GroupVotingOpened,
                SubjectId = group.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }

        string message = isSingleOffer
            ? $"One seller offer was received. Members have 48 hours (until {dueOn:d MMM yyyy}) to accept or reject it."
            : $"Voting is now open on seller offers until {dueOn:d MMM yyyy}. {TieBreakerRule}";
        GroupFeed.Record(db, group.Id, message, clock);
    }

    private Task CheckSingleDeadlineAsync(Guid groupId, DateOnly today, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {groupId}")
                .SingleOrDefaultAsync(token);
            if (group is not { Status: BuyingGroupStatus.Negotiating })
                return;

            var request = await db.BulkPurchaseRequests
                .Include(r => r.Targets)
                .Include(r => r.Offers)
                .SingleOrDefaultAsync(r => r.GroupId == groupId, token);
            if (request is not { DeadlineCheckedAtUtc: null } || request.ResponseDeadline >= today)
                return;

            DateTimeOffset now = clock.GetUtcNow();
            foreach (BulkPurchaseRequestTarget target in request.Targets)
            {
                if (target.Status == BulkPurchaseTargetStatus.Pending)
                {
                    target.Status = BulkPurchaseTargetStatus.NoResponse;
                    target.UpdatedAtUtc = now;
                }
            }

            request.DeadlineCheckedAtUtc = now;
            bool anyOffers = request.Targets.Any(t => t.Status == BulkPurchaseTargetStatus.Responded);
            if (!anyOffers && request.Offers.Count == 0)
            {
                request.NoOffersPrompted = true;
                GroupFeed.Record(
                    db,
                    group.Id,
                    "The 7-day seller response deadline passed with no seller offers. The organiser can extend the deadline, adjust the target price, or dissolve the group.",
                    clock);
                Guid[] memberIds = await db.BuyingGroupMembers.AsNoTracking()
                    .Where(m => m.GroupId == group.Id)
                    .Select(m => m.MemberId)
                    .ToArrayAsync(token);
                foreach (Guid memberId in memberIds)
                {
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = memberId,
                        Kind = AlertKind.BulkPurchaseNoOffers,
                        SubjectId = group.Id,
                        Title = group.Name,
                        CreatedAtUtc = now
                    });
                }
            }
            else if (request.Offers.Count == 1 && request.VotingOpenedAtUtc is null)
            {
                await OpenVotingAsync(db, group, request, isSingleOffer: true, clock, token);
            }
            else if (request.Offers.Count >= 2 && request.VotingOpenedAtUtc is null)
            {
                await OpenVotingAsync(db, group, request, isSingleOffer: false, clock, token);
            }
            else
            {
                GroupFeed.Record(
                    db,
                    group.Id,
                    "The 7-day seller response deadline has passed. Non-responding sellers were marked No Response.",
                    clock);
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });

    internal static async Task<IResult> ListForSellerAsync(
        HttpContext context,
        SellerCatalogues catalogues,
        CatalogueDbContext db,
        CategoryTreeCache tree,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { } business } catalogue)
            return Results.Forbid();

        CommerceRole sellerRole = catalogue.SellerRole;
        DateOnly today = Ireland.Today(clock);
        var rows = await db.BulkPurchaseRequestTargets.AsNoTracking()
            .Where(t => t.BusinessId == business.Id && t.SellerRole == sellerRole &&
                        t.Status != BulkPurchaseTargetStatus.Declined)
            .OrderBy(t => t.Request.ResponseDeadline)
            .ThenBy(t => t.RequestId)
            .Select(t => new
            {
                t.RequestId,
                t.Request.GroupId,
                GroupName = t.Request.Group.Name,
                t.Request.Group.Focus,
                t.Request.Group.CategoryId,
                t.Request.Group.ProductId,
                GroupStatus = t.Request.Group.Status,
                t.Request.CombinedQuantity,
                t.Request.MemberCount,
                t.Request.Scope,
                t.Request.TargetPrice,
                t.Request.ResponseDeadline,
                t.Request.SentAtUtc,
                t.Status,
                t.Request.MoqShortfallDetected,
                t.Request.SellerShortfallDecision,
                t.Request.GroupShortfallDecision,
                CommittedQuantity = t.Request.Commitments
                    .Where(c => c.Status == CommitmentStatus.Confirmed)
                    .Sum(c => c.Quantity)
            })
            .ToArrayAsync(token);
        if (rows.Length == 0)
            return Results.Ok(new { Items = Array.Empty<SellerGroupRequestSummary>() });

        Guid[] requestIds = [.. rows.Select(r => r.RequestId)];
        Dictionary<Guid, SellerOfferView> offers = await db.SellerGroupOffers.AsNoTracking()
            .Where(o => requestIds.Contains(o.RequestId) && o.BusinessId == business.Id && o.SellerRole == sellerRole)
            .Select(o => new
            {
                o.RequestId,
                Offer = new SellerOfferView(
                    o.Id, o.UnitPrice, o.MinQuantity, o.MaxQuantity, o.DeliveryTimeline,
                    o.ExpiryDate, o.Notes, o.Revision, o.SubmittedAtUtc, o.UpdatedAtUtc)
            })
            .ToDictionaryAsync(x => x.RequestId, x => x.Offer, token);

        var products = await db.Products.AsNoTracking()
            .Where(p => p.BusinessId == business.Id && p.SellerRole == sellerRole && p.State == ProductState.Active)
            .Select(p => new { p.Id, p.CategoryId, Sellable = p.Available - p.Reserved })
            .ToArrayAsync(token);
        var byProduct = products.ToDictionary(p => p.Id, p => p.Sellable);
        var categories = await tree.GetAsync(db, null, token);

        var items = rows.Select(r =>
        {
            int inventory;
            if (r.ProductId is { } pid && byProduct.TryGetValue(pid, out int exact))
                inventory = exact;
            else
            {
                HashSet<Guid> categoryIds = [.. DescendantIds(categories, r.CategoryId)];
                inventory = products.Where(p => categoryIds.Contains(p.CategoryId)).Sum(p => p.Sellable);
            }
            bool canRespond = r.GroupStatus == BuyingGroupStatus.Negotiating &&
                              (r.Status == BulkPurchaseTargetStatus.Responded || r.ResponseDeadline >= today);
            return new SellerGroupRequestSummary(
                r.RequestId,
                r.GroupId,
                r.GroupName,
                r.Focus,
                r.CategoryId,
                r.ProductId,
                r.CombinedQuantity,
                r.MemberCount,
                r.Scope,
                r.TargetPrice,
                r.ResponseDeadline,
                r.SentAtUtc,
                r.Status.ToString(),
                inventory,
                canRespond,
                offers.GetValueOrDefault(r.RequestId),
                r.MoqShortfallDetected,
                r.CommittedQuantity,
                r.SellerShortfallDecision.ToString(),
                r.GroupShortfallDecision.ToString());
        }).ToArray();
        return Results.Ok(new { Items = items });
    }

    internal static async Task<IResult> SubmitOfferAsync(
        Guid requestId,
        SubmitGroupOfferInput input,
        HttpContext context,
        SellerCatalogues catalogues,
        CatalogueDbContext db,
        AlertSender<CatalogueDbContext> alerts,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { IsComplete: true } business } catalogue)
            return Results.Forbid();

        DateOnly today = Ireland.Today(clock);
        if (input.Validate(today) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);

        Guid? groupId = await db.BulkPurchaseRequests.AsNoTracking()
            .Where(r => r.Id == requestId)
            .Select(r => (Guid?)r.GroupId)
            .SingleOrDefaultAsync(token);
        if (groupId is not { } gid)
            return Results.NotFound();

        CommerceRole sellerRole = catalogue.SellerRole;
        string? trimmedNotes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        string trimmedTimeline = input.DeliveryTimeline!.Trim();
        SellerOfferView? saved = null;

        IResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {gid}")
                .SingleOrDefaultAsync(token);
            if (group is null)
                return Results.NotFound();
            if (group.Status != BuyingGroupStatus.Negotiating)
                return Results.Conflict();

            var request = await db.BulkPurchaseRequests.SingleOrDefaultAsync(r => r.Id == requestId, token);
            var target = await db.BulkPurchaseRequestTargets.SingleOrDefaultAsync(
                t => t.RequestId == requestId && t.BusinessId == business.Id && t.SellerRole == sellerRole, token);
            if (request is null || target is null)
                return Results.NotFound();
            if (target.Status == BulkPurchaseTargetStatus.Declined)
                return Results.Conflict();

            DateTimeOffset now = clock.GetUtcNow();
            SellerGroupOffer? existing = await db.SellerGroupOffers.SingleOrDefaultAsync(
                o => o.RequestId == requestId && o.BusinessId == business.Id && o.SellerRole == sellerRole, token);
            AlertKind alertKind;
            string feedMessage;

            if (existing is null)
            {
                if (target.Status != BulkPurchaseTargetStatus.Pending || request.ResponseDeadline < today)
                    return Results.Conflict();

                existing = new SellerGroupOffer
                {
                    Id = Guid.NewGuid(),
                    RequestId = requestId,
                    GroupId = gid,
                    BusinessId = business.Id,
                    SellerRole = sellerRole,
                    UnitPrice = input.UnitPrice,
                    MinQuantity = input.MinQuantity,
                    MaxQuantity = input.MaxQuantity,
                    DeliveryTimeline = trimmedTimeline,
                    ExpiryDate = input.ExpiryDate!.Value,
                    Notes = trimmedNotes,
                    SubmittedAtUtc = now,
                    UpdatedAtUtc = now,
                    Revision = 1
                };
                db.SellerGroupOffers.Add(existing);
                target.Status = BulkPurchaseTargetStatus.Responded;
                target.UpdatedAtUtc = now;
                alertKind = AlertKind.GroupOfferReceived;
                feedMessage = $"{business.Name} submitted an offer of €{input.UnitPrice:0.00} per unit.";
            }
            else
            {
                if (request.VotingFinalisedAtUtc is not null || (request.VotingClosesAtUtc is { } closes && now >= closes))
                    return Results.Conflict();
                existing.UnitPrice = input.UnitPrice;
                existing.MinQuantity = input.MinQuantity;
                existing.MaxQuantity = input.MaxQuantity;
                existing.DeliveryTimeline = trimmedTimeline;
                existing.ExpiryDate = input.ExpiryDate!.Value;
                existing.Notes = trimmedNotes;
                existing.UpdatedAtUtc = now;
                existing.Revision++;
                target.Status = BulkPurchaseTargetStatus.Responded;
                target.UpdatedAtUtc = now;
                alertKind = AlertKind.GroupOfferRevised;
                feedMessage = $"{business.Name} revised their offer to €{input.UnitPrice:0.00} per unit.";
            }

            GroupFeed.Record(db, gid, feedMessage, clock);
            Guid[] memberIds = await db.BuyingGroupMembers.AsNoTracking()
                .Where(m => m.GroupId == gid)
                .Select(m => m.MemberId)
                .ToArrayAsync(token);
            foreach (Guid memberId in memberIds)
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = memberId,
                    Kind = alertKind,
                    SubjectId = gid,
                    Title = group.Name,
                    CreatedAtUtc = now
                });
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            saved = new SellerOfferView(
                existing.Id, existing.UnitPrice, existing.MinQuantity, existing.MaxQuantity,
                existing.DeliveryTimeline, existing.ExpiryDate, existing.Notes, existing.Revision,
                existing.SubmittedAtUtc, existing.UpdatedAtUtc);
            return Results.Ok(saved);
        });

        if (saved is not null)
            await alerts.DeliverAsync(token);
        return result;
    }

    internal static async Task<IResult> DeclineRequestAsync(
        Guid requestId,
        DeclineGroupRequestInput? input,
        HttpContext context,
        SellerCatalogues catalogues,
        CatalogueDbContext db,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { } business } catalogue)
            return Results.Forbid();

        string? reason = string.IsNullOrWhiteSpace(input?.Reason) ? null : input.Reason.Trim();
        if (reason?.Length > SellerGroupOffer.DeclineReasonLimit)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = [$"Use up to {SellerGroupOffer.DeclineReasonLimit} characters for a reason."]
            });
        }

        Guid? groupId = await db.BulkPurchaseRequests.AsNoTracking()
            .Where(r => r.Id == requestId)
            .Select(r => (Guid?)r.GroupId)
            .SingleOrDefaultAsync(token);
        if (groupId is not { } gid)
            return Results.NotFound();

        CommerceRole sellerRole = catalogue.SellerRole;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {gid}")
                .SingleOrDefaultAsync(token);
            if (group is null)
                return Results.NotFound();

            var target = await db.BulkPurchaseRequestTargets.SingleOrDefaultAsync(
                t => t.RequestId == requestId && t.BusinessId == business.Id && t.SellerRole == sellerRole, token);
            if (target is null)
                return Results.NotFound();
            if (target.Status == BulkPurchaseTargetStatus.Declined)
                return Results.NoContent();
            if (group.Status != BuyingGroupStatus.Negotiating ||
                target.Status is not (BulkPurchaseTargetStatus.Pending or BulkPurchaseTargetStatus.NoResponse))
                return Results.Conflict();

            target.Status = BulkPurchaseTargetStatus.Declined;
            target.DeclineReason = reason;
            target.UpdatedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });
    }

    private static Guid[] DescendantIds(IReadOnlyDictionary<Guid, Category> categories, Guid rootId) =>
        [.. categories.Values
            .Where(c => BuyerCatalogue.Ancestors(c, categories).Any(a => a.Id == rootId))
            .Select(c => c.Id)];
}
