using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal static class ProductDetails
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/products/{id:guid}", GetAsync);
        group.MapGet("/sellers/{id:guid}/{role}", GetSellerAsync);
    }

    private static async Task<IResult> GetAsync(Guid id, int? quantity, HttpContext context, CatalogueDbContext db,
        ICommerceDirectory commerce, BuyerSellers sellers, IMemberDirectory members, TimeProvider clock, CancellationToken token)
    {
        if (context.GetActiveCommerceRole() is not { } role || await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        // Direct links remain useful at zero stock, including for availability notifications.
        var product = await BuyerCatalogue.Published(db).Include(p => p.Tiers.Where(t => t.Role == null || t.Role == role))
            .SingleOrDefaultAsync(p => p.Id == id, token);
        if (product is null || await ProfileAsync(product.BusinessId, product.SellerRole, member.Id, db, sellers, token) is not { } seller)
            return Results.NotFound();
        int units = quantity ?? product.MinimumOrderQuantity;
        if (units < product.MinimumOrderQuantity)
            return Results.BadRequest();

        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, token);
        var images = await db.ProductImages.Where(i => i.ProductId == id)
            .OrderBy(i => i.Position).Select(i => i.Id).ToArrayAsync(token);
        if (images.Length == 0)
            return Results.NotFound();
        return Results.Ok(new
        {
            product.Id, product.Name, product.Description, product.Unit, product.MinimumOrderQuantity,
            product.IsFinalSale, product.Brand, product.Highlights, product.Specifications, product.StockStatus,
            Images = images, Seller = seller, Quantity = units,
            Subscribed = await db.RestockRequests.AnyAsync(r => r.ProductId == id && r.MemberId == member.Id, token),
            IsYours = (await commerce.FindBusinessAsync(member.Id, token))?.Id == product.BusinessId,
            Price = ProductPricing.Quote(product, role, units, seller.Business.IsNotVatRegistered, Ireland.Today(clock)),
            Breadcrumbs = BuyerCatalogue.Ancestors(categories[product.CategoryId], categories)
                .Select(c => new { c.Id, c.Name, Path = c.Name })
        });
    }

    private static async Task<IResult> GetSellerAsync(Guid id, CommerceRole role, HttpContext context, CatalogueDbContext db,
        BuyerSellers sellers, IMemberDirectory members, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!await BuyerCatalogue.Published(db).AnyAsync(p => p.BusinessId == id && p.SellerRole == role, token))
            return Results.NotFound();
        var profile = await ProfileAsync(id, role, member.Id, db, sellers, token);
        return profile is null ? Results.NotFound() : Results.Ok(profile);
    }

    private sealed record SellerProfile(VisibleSeller Business, bool Collection, Dictionary<string, decimal> Fees);

    private static async Task<SellerProfile?> ProfileAsync(Guid id, CommerceRole role, Guid buyerId, CatalogueDbContext db,
        BuyerSellers sellers, CancellationToken token)
    {
        var seller = (await sellers.FindAsync([id], buyerId, token)).SingleOrDefault(s => s.Role == role);
        if (seller is null)
            return null;
        var delivery = await db.DeliverySettings.AsNoTracking().Include(s => s.Fees)
            .SingleOrDefaultAsync(s => s.BusinessId == id, token);
        return new SellerProfile(seller, delivery?.Collection ?? false,
            delivery?.Fees.OrderBy(f => f.County).ToDictionary(f => f.County, f => f.Amount) ?? []);
    }
}
