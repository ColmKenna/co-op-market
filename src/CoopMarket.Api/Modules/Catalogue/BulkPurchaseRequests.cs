using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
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
    string Status);

internal sealed class BulkPurchaseRequests(
    CatalogueDbContext db,
    ICommerceDirectory commerce,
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
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(error, "Bulk purchase request deadlines will be checked again next minute");
        }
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
            if (!anyOffers)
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
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { } business } catalogue)
            return Results.Forbid();

        CommerceRole sellerRole = catalogue.SellerRole;
        var items = await db.BulkPurchaseRequestTargets.AsNoTracking()
            .Where(t => t.BusinessId == business.Id && t.SellerRole == sellerRole)
            .OrderBy(t => t.Request.ResponseDeadline)
            .ThenBy(t => t.RequestId)
            .Select(t => new SellerGroupRequestSummary(
                t.RequestId,
                t.Request.GroupId,
                t.Request.Group.Name,
                t.Request.Group.Focus,
                t.Request.Group.CategoryId,
                t.Request.Group.ProductId,
                t.Request.CombinedQuantity,
                t.Request.MemberCount,
                t.Request.Scope,
                t.Request.TargetPrice,
                t.Request.ResponseDeadline,
                t.Request.SentAtUtc,
                t.Status.ToString()))
            .ToArrayAsync(token);
        return Results.Ok(new { Items = items });
    }

    private static Guid[] DescendantIds(IReadOnlyDictionary<Guid, Category> categories, Guid rootId) =>
        [.. categories.Values
            .Where(c => BuyerCatalogue.Ancestors(c, categories).Any(a => a.Id == rootId))
            .Select(c => c.Id)];
}
