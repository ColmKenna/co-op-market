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
        BuyerSellers Sellers, IServiceScopeFactory Scopes, IMemberDirectory Members, TimeProvider Clock, CategoryTreeCache Categories);

    internal sealed record SellerProfile(
        VisibleSeller Business, bool Collection, Dictionary<string, decimal> Fees, RatingSummary? Rating, RatingPage? Reviews = null);

    private static async Task<IResult> GetAsync(
        Guid id, int? quantity, [AsParameters] DetailsServices services, CancellationToken token)
    {
        if (services.Context.GetActiveCommerceRole() is not { } role ||
            await services.Members.FindAsync(services.Context.User, token) is not { } member)
            return Results.Forbid();
        // Direct links remain useful at zero stock, including for availability notifications.
        var details = services.Db.Products.AsNoTracking()
            .Where(p => p.Id == id && p.State == ProductState.Active && p.UnitPrice != null)
            .Include(p => p.Tiers.Where(t => t.Role == null || t.Role == role))
            .Select(p => new
            {
                Product = p,
                Images = p.Images.OrderBy(i => i.Position).Select(i => i.Id).ToArray(),
                Subscribed = services.Db.RestockRequests.Any(r => r.ProductId == p.Id && r.MemberId == member.Id)
            }).AsSingleQuery().SingleOrDefaultAsync(token);
        var business = services.Commerce.FindBusinessAsync(member.Id, token);
        await Task.WhenAll(details, business);
        if (await details is not { Images.Length: > 0 } item)
            return Results.NotFound();

        var product = item.Product;
        var seller = await ProfileAsync(product.BusinessId, product.SellerRole, member.Id, services.Db,
            services.Sellers, services.Scopes, token);
        if (seller is null)
            return Results.NotFound();
        if (ResolveQuantity(quantity, product.MinimumOrderQuantity) is not { } units)
            return Results.BadRequest();

        var categories = await services.Categories.GetAsync(services.Db, product.CategoryId, token);
        if (!categories.ContainsKey(product.CategoryId))
            return Results.NotFound();
        if (role == CommerceRole.Customer)
            await CategoryHistory.RecordAsync(services.Db, member.Id, role, product.CategoryId, token);
        var price = ProductPricing.Quote(product, role, units, seller.Business.IsNotVatRegistered, Ireland.Today(services.Clock));
        return Results.Ok(BuildDetailsPayload(product, seller, item.Images, units, item.Subscribed,
            (await business)?.Id == product.BusinessId, price, categories));
    }

    internal static int? ResolveQuantity(int? requested, int minimumOrderQuantity)
    {
        int units = requested ?? minimumOrderQuantity;
        return units < minimumOrderQuantity ? null : units;
    }

    internal static object BuildDetailsPayload(
        Product product, SellerProfile seller, Guid[] images, int units,
        bool subscribed, bool isYours, BuyerPrice price, IReadOnlyDictionary<Guid, Category> categories) => new
    {
        product.Id, product.Name, product.Description, product.Unit, product.MinimumOrderQuantity,
        product.IsFinalSale, product.Brand, product.Highlights, product.Specifications, product.StockStatus,
        Images = images, Seller = seller, Quantity = units,
        Subscribed = subscribed, IsYours = isYours, Price = price,
        Breadcrumbs = BuyerCatalogue.Ancestors(categories[product.CategoryId], categories)
            .Select(c => new { c.Id, c.Name, Path = c.Name })
    };

    private static async Task<IResult> GetSellerAsync(Guid id, CommerceRole role, int? page, HttpContext context, CatalogueDbContext db,
        BuyerSellers sellers, IServiceScopeFactory scopes, IMemberDirectory members, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!await BuyerCatalogue.Published(db).AnyAsync(p => p.BusinessId == id && p.SellerRole == role, token))
            return Results.NotFound();
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;
        var profile = await ProfileAsync(id, role, member.Id, db, sellers, scopes, token, page);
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
        BuyerSellers sellers, IServiceScopeFactory scopes, CancellationToken token, int? page = null)
    {
        var visible = sellers.FindAsync([id], buyerId, token);
        var settings = db.DeliverySettings.AsNoTracking().Include(s => s.Fees)
            .SingleOrDefaultAsync(s => s.BusinessId == id, token);
        var rating = ReadRatingAsync(scopes, id, role, page, token);
        await Task.WhenAll(visible, settings, rating);
        var seller = (await visible).SingleOrDefault(s => s.Role == role);
        if (seller is null)
            return null;
        var delivery = await settings;
        var (summary, reviews) = await rating;
        return new SellerProfile(seller, delivery?.Collection ?? false,
            delivery?.Fees.OrderBy(f => f.County).ToDictionary(f => f.County, f => f.Amount) ?? [], summary, reviews);
    }

    private static async Task<(RatingSummary?, RatingPage?)> ReadRatingAsync(
        IServiceScopeFactory scopes, Guid id, CommerceRole role, int? page, CancellationToken token)
    {
        // BuyerSellers uses the request's OrderingDbContext for blocks while we read ratings.
        await using var scope = scopes.CreateAsyncScope();
        var ratings = scope.ServiceProvider.GetRequiredService<IRatings>();
        if (page is { } number)
        {
            var reviews = await ratings.FindAboutSellerAsync(id, role, number, token);
            return (reviews.Summary, reviews);
        }
        return ((await ratings.SummarizeSellersAsync([id], token)).GetValueOrDefault((id, role)), null);
    }
}
