using System.Data.Common;
using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal interface ICatalogueDirectory
{
    Task CompleteProfileAsync(Guid businessId, CancellationToken token);
    Task EraseAsync(Guid memberId, CancellationToken token);

    /// <returns>Those of these sellers that trade, and that didn't block the buyer.</returns>
    Task<List<VisibleSeller>> FindSellersAsync(Guid[] businessIds, Guid buyerId, CancellationToken token);

    /// <summary>What a buyer in this role pays now for these quantities. Leaves out what isn't for sale.</summary>
    /// <param name="quantities">How many of each product.</param>
    Task<Dictionary<Guid, ProductOffer>> FindOffersAsync(
        IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token);

    /// <summary>
    ///     The same as <see cref="FindOffersAsync" />, but nobody can change these products until the caller's transaction
    ///     ends.
    /// </summary>
    Task<Dictionary<Guid, ProductOffer>> LockOffersAsync(
        DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token);

    /// <summary>
    ///     Sets these quantities aside, as part of the caller's transaction. Lock the offers first, and check that there is
    ///     enough. Call <see cref="DeliverAlertsAsync" /> once it is committed.
    /// </summary>
    Task ReserveAsync(DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities,
        IReadOnlyDictionary<Guid, Guid> owners, CancellationToken token);

    /// <summary>Ends what <see cref="ReserveAsync" /> did, as part of the caller's transaction. Skips products that are gone.</summary>
    /// <param name="hasLeft">Whether the goods left the seller. Otherwise they are for sale again.</param>
    Task ReleaseAsync(DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, bool hasLeft, CancellationToken token);

    Task DeliverAlertsAsync(CancellationToken token);

    /// <returns>How these sellers deliver. Leaves out those who never said.</returns>
    Task<Dictionary<Guid, DeliveryOffer>> FindDeliveryAsync(Guid[] businessIds, CancellationToken token);

    Task<RetailerDiscovery> FindRetailerDiscoveryAsync(
        Guid buyerId, string? county, Dictionary<Guid, int> purchases, CancellationToken token);

    Task<CustomerDiscovery> FindCustomerDiscoveryAsync(
        Guid buyerId, string? county, Dictionary<Guid, int> purchases, CancellationToken token);

    Task<CustomerNewsPage> FindCustomerNewsAsync(Guid buyerId, string? county, int page, CancellationToken token);

    Task<ReferencedProductInfo[]> FindWholesalerProductsAsync(Guid businessId, Guid[] productIds, CancellationToken token);
    Task<ReferencedProductInfo[]> ListWholesalerProductsAsync(Guid businessId, CancellationToken token);
    Task<Dictionary<Guid, bool>> FindProductAvailabilityAsync(Guid[] productIds, CancellationToken token);
}

internal sealed record ReferencedProductInfo(
    Guid Id, string Name, Guid? ImageId, decimal? RetailerUnitPrice, bool IsAvailable);

internal sealed record DashboardCategory(Guid Id, string Name, int ProductCount);

internal sealed record DashboardPick(
    Guid Id, string Name, Guid ImageId, string SellerName, decimal UnitPrice, string VatLabel, string Unit);

internal sealed record DashboardSellerSource(Guid Id, string Name, string Place, int ProductCount);

internal sealed record RetailerDiscovery(HomeCategories Browser, IReadOnlyList<DashboardSellerSource> Wholesalers);

internal sealed record CustomerDiscovery(
    HomeCategories Browser,
    IReadOnlyList<DashboardPick> Picks,
    IReadOnlyList<DashboardSellerSource> Retailers,
    IReadOnlyList<CustomerUpdate> News,
    CustomerGroups BuyingGroups);

/// <param name="Fees">What the buyer pays for one order, by county. Counties that the seller doesn't deliver to are missing.</param>
internal sealed record DeliveryOffer(bool Collection, IReadOnlyDictionary<string, decimal> Fees);

/// <param name="VatRate">In percent. Null when the seller isn't registered for VAT.</param>
internal sealed record ProductOffer(string Name, string Sku, string Unit, int MinimumOrderQuantity, int Sellable, Guid ImageId,
    VisibleSeller Seller, BuyerPrice Price, decimal? VatRate, bool IsFinalSale);

internal sealed class CatalogueData(CatalogueDbContext db, ICommerceDirectory commerce, BuyerSellers sellersFor,
    AlertSender<CatalogueDbContext> alerts, CategoryTreeCache categories, IServiceScopeFactory scopeFactory, TimeProvider clock)
    : IMemberDataSource, ICatalogueDirectory
{
    private const int PickLimit = 6;
    public async Task CompleteProfileAsync(Guid businessId, CancellationToken token)
    {
        var waiting = db.Products.Where(p => p.BusinessId == businessId &&
            p.State == ProductState.Draft && p.PublishOnCompletion);
        var now = clock.GetUtcNow();
        await waiting.Where(p => p.UnitPrice != null && p.Images.Any())
            .ExecuteUpdateAsync(set => set
                .SetProperty(p => p.State, ProductState.Active)
                .SetProperty(p => p.PublishedAtUtc, now)
                .SetProperty(p => p.PublishOnCompletion, false), token);
        // A missing price or photo at completion means the seller must publish manually.
        await waiting.ExecuteUpdateAsync(set => set.SetProperty(p => p.PublishOnCompletion, false), token);
    }

    public Task<List<VisibleSeller>> FindSellersAsync(Guid[] businessIds, Guid buyerId, CancellationToken token) =>
        sellersFor.FindAsync(businessIds, buyerId, token);

    public Task<Dictionary<Guid, ProductOffer>> FindOffersAsync(
        IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token) =>
        QuoteAsync(db, quantities, buyerId, role, token);

    public async Task<Dictionary<Guid, ProductOffer>> LockOffersAsync(
        DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token)
    {
        await using CatalogueDbContext shared = await JoinAsync(transaction, token);
        string json = JsonSerializer.Serialize(quantities.Keys.Order());
        await shared.Database.ExecuteSqlAsync($"""
            SELECT p.Id
            FROM (SELECT TOP (2147483647) CONVERT(uniqueidentifier, [value]) AS Id
                  FROM OPENJSON({json}) ORDER BY CONVERT(int, [key])) AS batch
            INNER JOIN [catalogue].[Products] AS p WITH (UPDLOCK, ROWLOCK) ON p.Id = batch.Id
            OPTION (MAXDOP 1, LOOP JOIN, FORCE ORDER)
            """, token);
        return await QuoteAsync(shared, quantities, buyerId, role, token);
    }

    public async Task ReserveAsync(
        DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities,
        IReadOnlyDictionary<Guid, Guid> owners, CancellationToken token)
    {
        await using CatalogueDbContext shared = await JoinAsync(transaction, token);
        Guid[] ids = [.. quantities.Keys];
        Product[] products = await shared.Products.Where(product => ids.Contains(product.Id)).ToArrayAsync(token);
        DateTimeOffset now = clock.GetUtcNow();
        foreach (Product product in products)
        {
            bool wasEnough = product.Sellable > product.LowStockThreshold;
            product.Reserved += quantities[product.Id];
            if (wasEnough && product.Sellable <= product.LowStockThreshold &&
                owners.TryGetValue(product.BusinessId, out Guid owner))
                shared.OutgoingAlerts.Add(LowStock(product, owner, now));
        }

        await shared.SaveChangesAsync(token);
    }

    public async Task ReleaseAsync(
        DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, bool hasLeft, CancellationToken token)
    {
        await using CatalogueDbContext shared = await JoinAsync(transaction, token);
        string json = JsonSerializer.Serialize(quantities.OrderBy(item => item.Key)
            .Select(item => new { Id = item.Key, Quantity = item.Value }));
        await shared.Database.ExecuteSqlAsync($"""
            UPDATE p SET Reserved = p.Reserved - batch.Quantity,
                         Available = p.Available - CASE WHEN {hasLeft} = 1 THEN batch.Quantity ELSE 0 END
            FROM (SELECT TOP (2147483647) CONVERT(uniqueidentifier, JSON_VALUE([value], '$.Id')) AS Id,
                         CONVERT(int, JSON_VALUE([value], '$.Quantity')) AS Quantity
                  FROM OPENJSON({json}) ORDER BY CONVERT(int, [key])) AS batch
            INNER JOIN [catalogue].[Products] AS p ON p.Id = batch.Id
            OPTION (MAXDOP 1, LOOP JOIN, FORCE ORDER)
            """, token);
    }

    public Task DeliverAlertsAsync(CancellationToken token) => alerts.DeliverAsync(token);

    public Task<Dictionary<Guid, DeliveryOffer>> FindDeliveryAsync(Guid[] businessIds, CancellationToken token) =>
        db.DeliverySettings.AsNoTracking().Include(settings => settings.Fees)
            .Where(settings => businessIds.Contains(settings.BusinessId))
            .ToDictionaryAsync(settings => settings.BusinessId, settings => new DeliveryOffer(
                settings.Collection, settings.Fees.ToDictionary(fee => fee.County, fee => fee.Amount)), token);

    public async Task<RetailerDiscovery> FindRetailerDiscoveryAsync(
        Guid buyerId, string? county, Dictionary<Guid, int> purchases, CancellationToken token)
    {
        var products = BuyerCatalogue.VisibleForRole(db, CommerceRole.Retailer);
        var browse = await BuyerCatalogue.BrowseAsync(products, db, sellersFor, categories, buyerId, token);
        HomeCategories browser = await CategoryHistory.ReadAsync(db, browse, buyerId, CommerceRole.Retailer, purchases, token);
        var counts = await products
            .Where(p => p.SellerRole == CommerceRole.Wholesaler && p.Available > p.Reserved)
            .Where(p => county == null || db.DeliverySettings.Any(
                settings => settings.BusinessId == p.BusinessId && settings.Fees.Any(fee => fee.County == county)))
            .GroupBy(p => p.BusinessId).Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, token);
        return new RetailerDiscovery(browser,
        [
            .. browse.Sellers.Values.Where(s => s.Role == CommerceRole.Wholesaler && counts.ContainsKey(s.Id))
                .Select(s => new DashboardSellerSource(s.Id, s.Name, s.Place, counts[s.Id]))
        ]);
    }

    public async Task<CustomerDiscovery> FindCustomerDiscoveryAsync(
        Guid buyerId, string? county, Dictionary<Guid, int> purchases, CancellationToken token)
    {
        var available = BuyerCatalogue.VisibleForRole(db, CommerceRole.Customer);
        var browse = await BuyerCatalogue.BrowseAsync(available, db, sellersFor, categories, buyerId, token);
        HomeCategories browser = await CategoryHistory.ReadAsync(db, browse, buyerId, CommerceRole.Customer, purchases, token);
        DateOnly today = Ireland.Today(clock);
        CustomerGroups buyingGroups = await CustomerGroups.ReadAsync(db, buyerId, county, browse, purchases, today, token);
        var (groups, sellers, _, _) = browse;
        if (sellers.Count == 0)
            return new CustomerDiscovery(browser, [], [], [], buyingGroups);

        DashboardSellerSource[] retailers =
        [
            .. groups
                .Where(g => g.SellerRole == CommerceRole.Retailer && sellers.ContainsKey((g.BusinessId, CommerceRole.Retailer)))
                .GroupBy(g => g.BusinessId)
                .Select(g =>
                {
                    VisibleSeller retailer = sellers[(g.Key, CommerceRole.Retailer)];
                    return new DashboardSellerSource(retailer.Id, retailer.Name, retailer.Place, g.Sum(x => x.Count));
                })
        ];

        Guid[] visibleBusinessIds = [.. sellers.Keys.Select(k => k.Id).Distinct()];
        List<DashboardPick> picks = [];
        HashSet<Guid> pickedIds = [];
        Guid[] delivering = county is null ? [] : await DeliveringAsync(visibleBusinessIds, county, token);
        if (delivering.Length > 0)
            await LoadPicksAsync(delivering, PickLimit);

        if (picks.Count < PickLimit)
            await LoadPicksAsync(visibleBusinessIds, PickLimit - picks.Count);

        CustomerNewsPage news = await CustomerNews.ReadAsync(available, sellers, county, delivering, today, 1, 6, token);
        return new CustomerDiscovery(browser, picks, retailers, news.Items, buyingGroups);

        async Task LoadPicksAsync(Guid[] candidateBusinessIds, int needed)
        {
            var items = await available
                .Where(p => candidateBusinessIds.Contains(p.BusinessId) && !pickedIds.Contains(p.Id))
                .OrderByDescending(p => p.PublishedAtUtc).ThenBy(p => p.Id)
                .Take(needed * 2)
                .Select(p => new
                {
                    Product = p,
                    ImageId = p.Images.OrderBy(i => i.Position).Select(i => i.Id).First(),
                    Tiers = p.Tiers.Where(t => t.Role == null || t.Role == CommerceRole.Customer).ToArray()
                })
                .ToArrayAsync(token);
            foreach (var item in items)
            {
                if (picks.Count >= PickLimit || pickedIds.Contains(item.Product.Id))
                    break;
                if (!sellers.TryGetValue((item.Product.BusinessId, item.Product.SellerRole), out var seller))
                    continue;
                item.Product.Tiers.AddRange(item.Tiers);
                BuyerPrice price = ProductPricing.Quote(
                    item.Product, CommerceRole.Customer, item.Product.MinimumOrderQuantity, seller.IsNotVatRegistered, today);
                pickedIds.Add(item.Product.Id);
                picks.Add(new DashboardPick(
                    item.Product.Id, item.Product.Name, item.ImageId, seller.Name,
                    price.UnitPrice, price.VatLabel, item.Product.Unit));
            }
        }
    }

    public async Task<CustomerNewsPage> FindCustomerNewsAsync(Guid buyerId, string? county, int page, CancellationToken token)
    {
        if (county is null)
            return new CustomerNewsPage([], false);

        var available = BuyerCatalogue.Published(db).Where(p => p.Available > p.Reserved);
        Guid[] ids = await available.Select(p => p.BusinessId).Distinct().ToArrayAsync(token);
        var sellers = (await sellersFor.FindAsync(ids, buyerId, token)).ToDictionary(s => (s.Id, s.Role));
        Guid[] delivering = await DeliveringAsync(ids, county, token);
        return await CustomerNews.ReadAsync(available, sellers, county, delivering, Ireland.Today(clock), page, 20, token);
    }

    private Task<Guid[]> DeliveringAsync(Guid[] ids, string county, CancellationToken token) =>
        db.DeliverySettings.AsNoTracking()
            .Where(s => ids.Contains(s.BusinessId) && s.Fees.Any(f => f.County == county))
            .Select(s => s.BusinessId).ToArrayAsync(token);

    internal static OutgoingAlert LowStock(Product product, Guid ownerId, DateTimeOffset now) => new()
    {
        MemberId = ownerId, Kind = AlertKind.LowStock, SubjectId = product.Id,
        Title = $"{product.Name} · {product.Sellable} units left", CreatedAtUtc = now
    };

    /// <summary>Works on another module's connection, so that its changes and this module's are saved together or not at all.</summary>
    private static async Task<CatalogueDbContext> JoinAsync(DbTransaction transaction, CancellationToken token)
    {
        var shared = new CatalogueDbContext(
            new DbContextOptionsBuilder<CatalogueDbContext>().UseSqlServer(transaction.Connection!).Options);
        await shared.Database.UseTransactionAsync(transaction, token);
        return shared;
    }

    private async Task<Dictionary<Guid, ProductOffer>> QuoteAsync(CatalogueDbContext source,
        IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token)
    {
        Guid[] ids = [.. quantities.Keys];
        var products = await BuyerCatalogue.Published(source).Where(p => ids.Contains(p.Id))
            .Include(p => p.Tiers.Where(t => t.Role == null || t.Role == role))
            .Select(p => new
            {
                Product = p, ImageId = p.Images.OrderBy(i => i.Position).Select(i => i.Id).First()
            }).ToArrayAsync(token);
        if (products.Length == 0)
            return [];

        var sellers = (await sellersFor.FindAsync([.. products.Select(p => p.Product.BusinessId).Distinct()], buyerId, token))
            .ToDictionary(s => (s.Id, s.Role));
        DateOnly today = Ireland.Today(clock);
        Dictionary<Guid, ProductOffer> offers = [];
        foreach (var (product, imageId) in products.Select(p => (p.Product, p.ImageId)))
        {
            if (sellers.TryGetValue((product.BusinessId, product.SellerRole), out var seller))
                offers[product.Id] = new ProductOffer(product.Name, product.Sku, product.Unit, product.MinimumOrderQuantity,
                    product.Sellable, imageId, seller,
                    ProductPricing.Quote(product, role, quantities[product.Id], seller.IsNotVatRegistered, today),
                    seller.IsNotVatRegistered ? null : product.VatRate, product.IsFinalSale);
        }
        return offers;
    }

    public async Task EraseAsync(Guid memberId, CancellationToken token)
    {
        await db.GroupOrderManifests.Where(m => m.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.GroupOrders.Where(o => db.BuyingGroups.Any(g => g.Id == o.GroupId && g.OrganiserId == memberId)).ExecuteDeleteAsync(token);
        await db.BuyingGroups.Where(g => g.OrganiserId == memberId).ExecuteDeleteAsync(token);
        await db.BuyingGroupMessages.Where(m => m.AuthorId == memberId).ExecuteDeleteAsync(token);
        await db.BuyingGroupOfferVotes.Where(v => v.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.BuyingGroupCommitments.Where(c => c.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.BuyingGroupMembers.Where(m => m.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.DismissedGroupSuggestions.Where(d => d.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.CategoryVisits.Where(v => v.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.RestockRequests.Where(r => r.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.OutgoingAlerts.Where(a => a.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.ProductChanges.Where(c => c.MemberId == memberId)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.MemberId, (Guid?)null), token);
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
        {
            await db.GroupOrders.Where(o => o.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.SellerGroupOffers.Where(o => o.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.BulkPurchaseRequestTargets.Where(t => t.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.DeliverySettings.Where(s => s.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.Products.Where(p => p.BusinessId == business.Id).ExecuteDeleteAsync(token);
        }
    }

    public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken token)
    {
        // Use an isolated scope so CommerceDbContext is never shared concurrently with CommerceData.
        Task<SellerBusiness?> businessTask = FindBusinessInScopeAsync(member.Id, token);
        var requests = await db.RestockRequests.Where(r => r.MemberId == member.Id)
            .OrderBy(r => r.RequestedAtUtc).Select(r => new { r.ProductId, r.RequestedAtUtc }).ToArrayAsync(token);
        var changes = await db.ProductChanges.Where(c => c.MemberId == member.Id).OrderBy(c => c.AtUtc)
            .Select(c => new { Product = c.Product.Name, Kind = c.Kind.ToString(), c.AtUtc }).ToArrayAsync(token);
        var visits = await db.CategoryVisits.AsNoTracking().Where(v => v.MemberId == member.Id)
            .OrderBy(v => v.Role).ThenBy(v => v.CategoryId)
            .Select(v => new { Role = v.Role.ToString(), v.CategoryId, v.Visits }).ToArrayAsync(token);
        var memberships = await db.BuyingGroupMembers.AsNoTracking().Where(m => m.MemberId == member.Id)
            .OrderBy(m => m.GroupId)
            .Select(m => new
            {
                m.GroupId, m.Group.Name, m.Group.Focus, m.Group.Scope, m.Group.TargetSize, m.Group.TargetPrice, m.Group.Deadline,
                Status = m.Group.Status.ToString(), Organiser = m.Group.OrganiserId == member.Id,
                m.Quantity, m.PreferredProducts, m.PendingAction, m.ActionDueOn,
                BulkRequest = db.BulkPurchaseRequests.Where(r => r.GroupId == m.GroupId)
                    .Select(r => new { r.CombinedQuantity, r.ResponseDeadline, r.TargetPrice, r.NoOffersPrompted, r.SentAtUtc })
                    .SingleOrDefault(),
                Votes = db.BuyingGroupOfferVotes.Where(v => v.Request.GroupId == m.GroupId && v.MemberId == member.Id)
                    .Select(v => new { v.OfferId, v.Accepted, v.CastAtUtc })
                    .ToArray(),
                Commitment = db.BuyingGroupCommitments.Where(c => c.Request.GroupId == m.GroupId && c.MemberId == member.Id)
                    .Select(c => new
                    {
                        Status = c.Status.ToString(), c.Quantity, c.UnitPrice, c.TotalAmount,
                        c.RecipientName, c.Phone, c.AddressLine1, c.AddressLine2, c.Town, c.County, c.Postcode,
                        c.PaymentInvoiceReference, c.ConfirmedAtUtc, c.ExcludedAtUtc
                    })
                    .SingleOrDefault(),
                OrderPortion = db.GroupOrderManifests.Where(o => o.GroupOrder.GroupId == m.GroupId && o.MemberId == member.Id)
                    .Select(o => new
                    {
                        Status = o.GroupOrder.Status.ToString(), o.Quantity, o.TotalAmount,
                        o.EstimatedDeliveryDate, o.TrackingReference, o.DispatchedAtUtc,
                        o.ReceiptConfirmedAtUtc, DisputeReason = o.DisputeReason.HasValue ? o.DisputeReason.Value.ToString() : null,
                        o.DisputeNotes, o.DisputedAtUtc
                    })
                    .SingleOrDefault(),
                Messages = db.BuyingGroupMessages.Where(post => post.GroupId == m.GroupId && post.AuthorId == member.Id)
                    .OrderBy(post => post.Id).Select(post => new { post.Text, post.SentAtUtc }).ToArray()
            }).ToArrayAsync(token);
        var dismissed = await db.DismissedGroupSuggestions.AsNoTracking().Where(d => d.MemberId == member.Id)
            .OrderBy(d => d.DismissedAtUtc).ThenBy(d => d.GroupId)
            .Select(d => new { d.GroupId, d.DismissedAtUtc }).ToArrayAsync(token);
        var dismissedSection = new ExportSection("dismissedGroupSuggestions", "Buying group suggestions you dismissed", dismissed);
        var groups = new ExportSection("buyingGroups", "Your buying groups and product preferences", memberships);
        var history = new ExportSection("categoryVisits", "Your category visits by role", visits);
        var changed = new ExportSection("productChanges", "Changes you made to products", changes);
        var restock = new ExportSection("restockRequests", "Your restock requests", requests);
        if (await businessTask is not { } business)
            return PendingExportSections.Ready([changed, restock, history, groups, dismissedSection]);

        var products = await db.Products.AsNoTracking().Where(p => p.BusinessId == business.Id)
            .OrderBy(p => p.Sku)
            .Select(p => new
            {
                p.Id, p.Name, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Sku, p.Unit, p.MinimumOrderQuantity, p.IsFinalSale, Category = p.Category.Name,
                p.Available, p.Reserved, p.Incoming, p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc,
                p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate,
                Tiers = p.Tiers.OrderBy(t => t.Role).ThenBy(t => t.Quantity).Select(t => new { t.Role, t.Quantity, t.Price }).ToArray(),
                p.SellerRole, State = p.State.ToString(), p.PublishOnCompletion, p.CreatedAtUtc, p.PublishedAtUtc
            }).ToArrayAsync(token);
        ILookup<Guid, Guid> images = products.Length == 0
            ? Enumerable.Empty<Guid>().ToLookup(id => id)
            : (await db.ProductImages.Where(i => db.Products.Any(
                    p => p.Id == i.ProductId && p.BusinessId == business.Id))
                .OrderBy(i => i.Position).Select(i => new { i.Id, i.ProductId }).ToArrayAsync(token))
            .ToLookup(i => i.ProductId, i => i.Id);
        var delivery = await db.DeliverySettings.AsNoTracking().Where(s => s.BusinessId == business.Id)
            .Select(s => new
            {
                s.Collection, Fees = s.Fees.OrderBy(f => f.County).Select(f => new { f.County, f.Amount }).ToArray()
            }).ToArrayAsync(token);
        var groupRequests = await db.BulkPurchaseRequestTargets.AsNoTracking()
            .Where(t => t.BusinessId == business.Id)
            .OrderBy(t => t.Request.ResponseDeadline)
            .ThenBy(t => t.RequestId)
            .Select(t => new
            {
                t.Request.Group.Name,
                t.Request.Group.Focus,
                t.Request.CombinedQuantity,
                t.Request.MemberCount,
                t.Request.Scope,
                t.Request.TargetPrice,
                t.Request.ResponseDeadline,
                SellerRole = t.SellerRole.ToString(),
                Status = t.Status.ToString(),
                t.DeclineReason,
                t.Request.SentAtUtc,
                t.UpdatedAtUtc,
                Offers = db.SellerGroupOffers
                    .Where(o => o.RequestId == t.RequestId && o.BusinessId == business.Id && o.SellerRole == t.SellerRole)
                    .Select(o => new
                    {
                        o.UnitPrice, o.MinQuantity, o.MaxQuantity, o.DeliveryTimeline, o.ExpiryDate,
                        o.Notes, o.Revision, o.SubmittedAtUtc, o.UpdatedAtUtc
                    })
                    .ToArray()
            }).ToArrayAsync(token);
        return PendingExportSections.Ready([new ExportSection("products", "Your products", products.Select(p => new
        {
            p.Name, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Sku, p.Unit, p.MinimumOrderQuantity, p.IsFinalSale, p.Category,
            p.Available, p.Reserved, p.Incoming, p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc,
            p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate, p.Tiers,
            p.SellerRole, p.State, p.PublishOnCompletion, p.CreatedAtUtc, p.PublishedAtUtc,
            Images = images[p.Id].Select(id => new ExportPhoto(id, ct => db.ProductImages
                .Where(i => i.Id == id).Select(i => i.Content).SingleOrDefaultAsync(ct))).ToArray()
        }).ToArray()), new ExportSection("delivery", "Delivery and collection", delivery),
            new ExportSection("groupRequests", "Bulk purchase requests sent to your business", groupRequests),
            changed, restock, history, groups, dismissedSection]);
    }

    public async Task<ReferencedProductInfo[]> FindWholesalerProductsAsync(
        Guid businessId, Guid[] productIds, CancellationToken token)
    {
        if (productIds.Length == 0)
            return [];
        DateOnly today = Ireland.Today(clock);
        var rows = await db.Products.AsNoTracking()
            .Include(p => p.Tiers)
            .Include(p => p.Images)
            .Where(p => p.BusinessId == businessId && p.SellerRole == CommerceRole.Wholesaler &&
                        p.State == ProductState.Active && p.UnitPrice != null && productIds.Contains(p.Id))
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .ToArrayAsync(token);
        return [.. rows.Select(p => ToReferencedProduct(p, today))];
    }

    public async Task<ReferencedProductInfo[]> ListWholesalerProductsAsync(Guid businessId, CancellationToken token)
    {
        DateOnly today = Ireland.Today(clock);
        var rows = await db.Products.AsNoTracking()
            .Include(p => p.Tiers)
            .Include(p => p.Images)
            .Where(p => p.BusinessId == businessId && p.SellerRole == CommerceRole.Wholesaler &&
                        p.State == ProductState.Active && p.UnitPrice != null)
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .Take(50)
            .ToArrayAsync(token);
        return [.. rows.Select(p => ToReferencedProduct(p, today))];
    }

    public async Task<Dictionary<Guid, bool>> FindProductAvailabilityAsync(Guid[] productIds, CancellationToken token)
    {
        if (productIds.Length == 0)
            return [];
        Guid[] distinct = [.. productIds.Distinct()];
        return await db.Products.AsNoTracking()
            .Where(p => distinct.Contains(p.Id))
            .ToDictionaryAsync(
                p => p.Id,
                p => p.State == ProductState.Active && p.UnitPrice != null && (p.Available - p.Reserved) > 0,
                token);
    }

    private static ReferencedProductInfo ToReferencedProduct(Product p, DateOnly today)
    {
        decimal? price = p.UnitPrice is null
            ? null
            : ProductPricing.Quote(p, CommerceRole.Retailer, Math.Max(1, p.MinimumOrderQuantity), p.VatRate == 0, today).UnitPrice;
        Guid? imageId = p.Images.OrderBy(i => i.Position).Select(i => (Guid?)i.Id).FirstOrDefault();
        bool available = p.State == ProductState.Active && p.UnitPrice != null && (p.Available - p.Reserved) > 0;
        return new ReferencedProductInfo(p.Id, p.Name, imageId, price, available);
    }

    private async Task<SellerBusiness?> FindBusinessInScopeAsync(Guid memberId, CancellationToken token)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICommerceDirectory>().FindBusinessAsync(memberId, token);
    }
}
