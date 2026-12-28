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

    /// <returns>How many products each wholesaler has in stock. It doesn't check who may see them.</returns>
    /// <param name="county">Leaves out wholesalers that don't deliver there. Null for all of them.</param>
    Task<Dictionary<Guid, int>> CountWholesaleProductsAsync(string? county, CancellationToken token);
}

/// <param name="Fees">What the buyer pays for one order, by county. Counties that the seller doesn't deliver to are missing.</param>
internal sealed record DeliveryOffer(bool Collection, IReadOnlyDictionary<string, decimal> Fees);

/// <param name="VatRate">In percent. Null when the seller isn't registered for VAT.</param>
internal sealed record ProductOffer(string Name, string Sku, string Unit, int MinimumOrderQuantity, int Sellable, Guid ImageId,
    VisibleSeller Seller, BuyerPrice Price, decimal? VatRate, bool IsFinalSale);

internal sealed class CatalogueData(CatalogueDbContext db, ICommerceDirectory commerce, BuyerSellers sellersFor,
    AlertSender<CatalogueDbContext> alerts, IServiceScopeFactory scopeFactory, TimeProvider clock)
    : IMemberDataSource, ICatalogueDirectory
{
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

    public Task<Dictionary<Guid, int>> CountWholesaleProductsAsync(string? county, CancellationToken token) =>
        BuyerCatalogue.Published(db)
            .Where(product => product.SellerRole == CommerceRole.Wholesaler && product.Available > product.Reserved)
            .Where(product => county == null || db.DeliverySettings.Any(
                settings => settings.BusinessId == product.BusinessId && settings.Fees.Any(fee => fee.County == county)))
            .GroupBy(product => product.BusinessId).Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, token);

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
        await db.RestockRequests.Where(r => r.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.OutgoingAlerts.Where(a => a.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.ProductChanges.Where(c => c.MemberId == memberId)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.MemberId, (Guid?)null), token);
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
        {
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
        var changed = new ExportSection("productChanges", "Changes you made to products", changes);
        var restock = new ExportSection("restockRequests", "Your restock requests", requests);
        if (await businessTask is not { } business)
            return PendingExportSections.Ready([changed, restock]);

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
        return PendingExportSections.Ready([new ExportSection("products", "Your products", products.Select(p => new
        {
            p.Name, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Sku, p.Unit, p.MinimumOrderQuantity, p.IsFinalSale, p.Category,
            p.Available, p.Reserved, p.Incoming, p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc,
            p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate, p.Tiers,
            p.SellerRole, p.State, p.PublishOnCompletion, p.CreatedAtUtc, p.PublishedAtUtc,
            Images = images[p.Id].Select(id => new ExportPhoto(id, ct => db.ProductImages
                .Where(i => i.Id == id).Select(i => i.Content).SingleOrDefaultAsync(ct))).ToArray()
        }).ToArray()), new ExportSection("delivery", "Delivery and collection", delivery), changed, restock]);
    }

    private async Task<SellerBusiness?> FindBusinessInScopeAsync(Guid memberId, CancellationToken token)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICommerceDirectory>().FindBusinessAsync(memberId, token);
    }
}
