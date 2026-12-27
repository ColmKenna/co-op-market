using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members.DataExport;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal interface ICatalogueDirectory
{
    Task EraseAsync(Guid memberId, CancellationToken token);
}

internal sealed class CatalogueData(CatalogueDbContext db, ICommerceDirectory commerce)
    : IMemberDataSource, ICatalogueDirectory
{
    public async Task EraseAsync(Guid memberId, CancellationToken token)
    {
        await db.OutgoingAlerts.Where(a => a.MemberId == memberId).ExecuteDeleteAsync(token);
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
            await db.Products.Where(p => p.BusinessId == business.Id).ExecuteDeleteAsync(token);
    }

    public async Task<IReadOnlyList<ExportSection>> CollectAsync(ExportedMember member, CancellationToken token)
    {
        if (await commerce.FindBusinessAsync(member.Id, token) is not { } business)
            return [];

        var images = (await db.ProductImages.Where(i => db.Products.Any(
                p => p.Id == i.ProductId && p.BusinessId == business.Id))
            .OrderBy(i => i.Position).Select(i => new { i.Id, i.ProductId }).ToArrayAsync(token))
            .ToLookup(i => i.ProductId, i => i.Id);
        var products = await db.Products.AsNoTracking().Where(p => p.BusinessId == business.Id)
            .OrderBy(p => p.Sku)
            .Select(p => new
            {
                p.Id, p.Name, p.Description, p.Sku, p.Unit, p.MinimumOrderQuantity, Category = p.Category.Name,
                p.Available, p.Reserved, p.Incoming, p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc,
                p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate,
                Tiers = p.Tiers.OrderBy(t => t.Role).ThenBy(t => t.Quantity).Select(t => new { t.Role, t.Quantity, t.Price }).ToArray(),
                p.SellerRole, State = p.State.ToString(), p.PublishOnCompletion, p.CreatedAtUtc, p.PublishedAtUtc
            }).ToArrayAsync(token);
        return [new ExportSection("products", "Your products", products.Select(p => new
        {
            p.Name, p.Description, p.Sku, p.Unit, p.MinimumOrderQuantity, p.Category,
            p.Available, p.Reserved, p.Incoming, p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc,
            p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate, p.Tiers,
            p.SellerRole, p.State, p.PublishOnCompletion, p.CreatedAtUtc, p.PublishedAtUtc,
            Images = images[p.Id].Select(id => new ExportPhoto(id, ct => db.ProductImages
                .Where(i => i.Id == id).Select(i => i.Content).SingleOrDefaultAsync(ct))).ToArray()
        }).ToArray())];
    }
}
