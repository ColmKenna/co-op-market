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
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
            await db.Products.Where(p => p.BusinessId == business.Id).ExecuteDeleteAsync(token);
    }

    public async Task<IReadOnlyList<ExportSection>> CollectAsync(ExportedMember member, CancellationToken token)
    {
        if (await commerce.FindBusinessAsync(member.Id, token) is not { } business)
            return [];

        var products = await db.Products.AsNoTracking().Where(p => p.BusinessId == business.Id)
            .OrderBy(p => p.Sku)
            .Select(p => new
            {
                p.Name, p.Description, p.Sku, p.Unit, p.MinimumOrderQuantity, Category = p.Category.Name,
                p.SellerRole, p.State, p.PublishOnCompletion, p.CreatedAtUtc
            }).ToArrayAsync(token);
        return [new ExportSection("products", "Your products", products)];
    }
}
