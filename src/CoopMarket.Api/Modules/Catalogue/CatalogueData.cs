using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members.DataExport;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal interface ICatalogueDirectory
{
    Task CompleteProfileAsync(Guid businessId, CancellationToken token);
    Task EraseAsync(Guid memberId, CancellationToken token);
}

internal sealed class CatalogueData(
    CatalogueDbContext db, ICommerceDirectory commerce, IServiceScopeFactory scopeFactory, TimeProvider clock)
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
