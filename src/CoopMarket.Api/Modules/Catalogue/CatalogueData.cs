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
}

internal sealed record ProductOffer(string Name, string Unit, int MinimumOrderQuantity, int Sellable, Guid ImageId,
    VisibleSeller Seller, BuyerPrice Price);

internal sealed class CatalogueData(CatalogueDbContext db, ICommerceDirectory commerce, BuyerSellers sellersFor,
    IServiceScopeFactory scopeFactory, TimeProvider clock)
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

    public async Task<Dictionary<Guid, ProductOffer>> FindOffersAsync(
        IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token)
    {
        Guid[] ids = [.. quantities.Keys];
        var products = await BuyerCatalogue.Published(db).Where(p => ids.Contains(p.Id))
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
                offers[product.Id] = new ProductOffer(product.Name, product.Unit, product.MinimumOrderQuantity,
                    product.Sellable, imageId, seller,
                    ProductPricing.Quote(product, role, quantities[product.Id], seller.IsNotVatRegistered, today));
        }
        return offers;
    }

    public async Task EraseAsync(Guid memberId, CancellationToken token)
    {
        await db.RestockRequests.Where(r => r.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.OutgoingAlerts.Where(a => a.MemberId == memberId).ExecuteDeleteAsync(token);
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
        var restock = new ExportSection("restockRequests", "Your restock requests", requests);
        if (await businessTask is not { } business)
            return PendingExportSections.Ready([restock]);

        var products = await db.Products.AsNoTracking().Where(p => p.BusinessId == business.Id)
            .OrderBy(p => p.Sku)
            .Select(p => new
            {
                p.Id, p.Name, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Sku, p.Unit, p.MinimumOrderQuantity, Category = p.Category.Name,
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
            p.Name, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Sku, p.Unit, p.MinimumOrderQuantity, p.Category,
            p.Available, p.Reserved, p.Incoming, p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc,
            p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate, p.Tiers,
            p.SellerRole, p.State, p.PublishOnCompletion, p.CreatedAtUtc, p.PublishedAtUtc,
            Images = images[p.Id].Select(id => new ExportPhoto(id, ct => db.ProductImages
                .Where(i => i.Id == id).Select(i => i.Content).SingleOrDefaultAsync(ct))).ToArray()
        }).ToArray()), new ExportSection("delivery", "Delivery and collection", delivery), restock]);
    }

    private async Task<SellerBusiness?> FindBusinessInScopeAsync(Guid memberId, CancellationToken token)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICommerceDirectory>().FindBusinessAsync(memberId, token);
    }
}
