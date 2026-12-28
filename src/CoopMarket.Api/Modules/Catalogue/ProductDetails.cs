using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal static class ProductDetails
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/products/{id:guid}", GetAsync);
        group.MapGet("/sellers/{id:guid}/{role}", GetSellerAsync);
        group.MapGet("/sellers/{id:guid}/{role}/ratings", GetRatingsAsync);
    }

    private sealed record DetailsServices(
        HttpContext Context, CatalogueDbContext Db, ICommerceDirectory Commerce,
        BuyerSellers Sellers, IRatings Ratings, IMemberDirectory Members, TimeProvider Clock);

    internal sealed record SellerProfile(
        VisibleSeller Business, bool Collection, Dictionary<string, decimal> Fees, RatingSummary? Rating);

    private static async Task<IResult> GetAsync(
        Guid id, int? quantity, [AsParameters] DetailsServices services, CancellationToken token)
    {
        if (services.Context.GetActiveCommerceRole() is not { } role ||
            await services.Members.FindAsync(services.Context.User, token) is not { } member)
            return Results.Forbid();
        // Direct links remain useful at zero stock, including for availability notifications.
        var product = await BuyerCatalogue.Published(services.Db)
            .Include(p => p.Tiers.Where(t => t.Role == null || t.Role == role))
            .SingleOrDefaultAsync(p => p.Id == id, token);
        if (product is null || await ProfileAsync(product.BusinessId, product.SellerRole, member.Id, services.Db, services.Sellers, services.Ratings, token) is not { } seller)
            return Results.NotFound();
        if (ResolveQuantity(quantity, product.MinimumOrderQuantity) is not { } units)
            return Results.BadRequest();

        return await BuildDetailsResultAsync(product, seller, units, role, member.Id, services, token);
    }

    internal static int? ResolveQuantity(int? requested, int minimumOrderQuantity)
    {
        int units = requested ?? minimumOrderQuantity;
        return units < minimumOrderQuantity ? null : units;
    }

    private static async Task<IResult> BuildDetailsResultAsync(
        Product product, SellerProfile seller, int units, CommerceRole role, Guid memberId,
        DetailsServices services, CancellationToken token)
    {
        var categories = await services.Db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, token);
        var images = await services.Db.ProductImages.Where(i => i.ProductId == product.Id)
            .OrderBy(i => i.Position).Select(i => i.Id).ToArrayAsync(token);
        if (images.Length == 0)
            return Results.NotFound();
        bool subscribed = await services.Db.RestockRequests.AnyAsync(
            r => r.ProductId == product.Id && r.MemberId == memberId, token);
        bool isYours = (await services.Commerce.FindBusinessAsync(memberId, token))?.Id == product.BusinessId;
        var price = ProductPricing.Quote(product, role, units, seller.Business.IsNotVatRegistered, Ireland.Today(services.Clock));
        return Results.Ok(BuildDetailsPayload(product, seller, images, units, subscribed, isYours, price, categories));
    }

    internal static object BuildDetailsPayload(
        Product product, SellerProfile seller, Guid[] images, int units,
        bool subscribed, bool isYours, BuyerPrice price, Dictionary<Guid, Category> categories) => new
    {
        product.Id, product.Name, product.Description, product.Unit, product.MinimumOrderQuantity,
        product.IsFinalSale, product.Brand, product.Highlights, product.Specifications, product.StockStatus,
        Images = images, Seller = seller, Quantity = units,
        Subscribed = subscribed, IsYours = isYours, Price = price,
        Breadcrumbs = BuyerCatalogue.Ancestors(categories[product.CategoryId], categories)
            .Select(c => new { c.Id, c.Name, Path = c.Name })
    };

    private static async Task<IResult> GetSellerAsync(Guid id, CommerceRole role, HttpContext context, CatalogueDbContext db,
        BuyerSellers sellers, IRatings ratings, IMemberDirectory members, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!await BuyerCatalogue.Published(db).AnyAsync(p => p.BusinessId == id && p.SellerRole == role, token))
            return Results.NotFound();
        var profile = await ProfileAsync(id, role, member.Id, db, sellers, ratings, token);
        return profile is null ? Results.NotFound() : Results.Ok(profile);
    }

    /// <summary>What buyers think of a seller, for everyone who can see the seller's page.</summary>
    private static async Task<IResult> GetRatingsAsync(Guid id, CommerceRole role, int? page, HttpContext context,
        CatalogueDbContext db, BuyerSellers sellers, IRatings ratings, IMemberDirectory members, CancellationToken token)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!await BuyerCatalogue.Published(db).AnyAsync(p => p.BusinessId == id && p.SellerRole == role, token) ||
            (await sellers.FindAsync([id], member.Id, token)).All(seller => seller.Role != role))
            return Results.NotFound();
        return Results.Ok(await ratings.FindAboutSellerAsync(id, role, page ?? 1, token));
    }
    private static async Task<SellerProfile?> ProfileAsync(Guid id, CommerceRole role, Guid buyerId, CatalogueDbContext db,
        BuyerSellers sellers, IRatings ratings, CancellationToken token)
    {
        var seller = (await sellers.FindAsync([id], buyerId, token)).SingleOrDefault(s => s.Role == role);
        if (seller is null)
            return null;
        var delivery = await db.DeliverySettings.AsNoTracking().Include(s => s.Fees)
            .SingleOrDefaultAsync(s => s.BusinessId == id, token);
        return new SellerProfile(seller, delivery?.Collection ?? false,
            delivery?.Fees.OrderBy(f => f.County).ToDictionary(f => f.County, f => f.Amount) ?? [],
            (await ratings.SummarizeSellersAsync([id], token)).GetValueOrDefault((id, role)));
    }
}
