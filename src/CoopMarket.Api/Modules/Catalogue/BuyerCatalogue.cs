using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record SearchInput(string? Q, decimal? Min, decimal? Max, int? Moq, int? Rating, Guid? Category,
    string? Seller, string? Stock, string? County, string? Sort, int? Number)
{
    public bool IsValid() =>
        Q?.Length is not > 160 && Min is not < 0 && Max is not < 0 && !(Min > Max) &&
        Moq is not < 1 && Rating is not (< 1 or > 5) && Number is not (< 1 or > 1000000) &&
        Seller is null or "Wholesaler" or "Retailer" && Stock is null or "available" or "out" &&
        (County is null or "collection" || DeliveryEndpoints.Counties.Contains(County)) &&
        Sort is null or "relevance" or "price" or "highest" or "rating" or "newest";
}

internal sealed record SearchCard(Guid Id, string Name, Guid ImageId, string Seller, CommerceRole SellerRole,
    decimal? Rating, decimal UnitPrice, string VatLabel, bool Sale, string Unit, int MinimumOrderQuantity,
    string StockStatus, DateTimeOffset? PublishedAtUtc);

internal static class BuyerCatalogue
{
    internal static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/catalogue")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Customer, CommerceRole.Retailer, CommerceRole.Wholesaler, CommerceRole.Salesperson)
            .WithTags(CatalogueModule.Name);
        group.MapGet("/products", SearchAsync);
        ProductDetails.Map(group);
        RestockNotifications.Map(group);
        group.MapGet("/products/{id:guid}/images/{imageId:guid}", ImageAsync);
    }

    internal static IQueryable<Product> Published(CatalogueDbContext db) =>
        db.Products.AsNoTracking().Where(p => p.State == ProductState.Active && p.UnitPrice != null && p.Images.Any());

    private static async Task<IResult> ImageAsync(Guid id, Guid imageId, BuyerSellers sellers,
        IMemberDirectory members, CatalogueDbContext db, HttpContext context, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        var item = await Published(db).Where(p => p.Id == id).Select(p => new { p.BusinessId, p.SellerRole })
            .SingleOrDefaultAsync(token);
        if (item is null || !(await sellers.FindAsync([item.BusinessId], member.Id, token)).Any(s => s.Role == item.SellerRole))
            return Results.NotFound();
        var bytes = await db.ProductImages.Where(i => i.ProductId == id && i.Id == imageId)
            .Select(i => i.Content).SingleOrDefaultAsync(token);
        context.Response.Headers.CacheControl = "private, no-store";
        return bytes is null ? Results.NotFound() : Results.File(bytes, "image/jpeg");
    }

    private static async Task<IResult> SearchAsync([AsParameters] SearchInput input, HttpContext context,
        CatalogueDbContext db, BuyerSellers visible, IRatings ratings, IMemberDirectory members, TimeProvider clock, CancellationToken token)
    {
        if (context.GetActiveCommerceRole() is not { } role || await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!input.IsValid())
            return Results.BadRequest();

        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, token);
        var paths = categories.Values.Select(c => new { c.Id, Chain = Ancestors(c, categories) }).ToArray();
        var products = Published(db).Where(p => p.Available > p.Reserved || (!p.AutoHide && role != CommerceRole.Customer));
        // Count before applying search filters. A product contributes once to every ancestor.
        var groups = await products.GroupBy(p => new { p.BusinessId, p.SellerRole, p.CategoryId })
            .Select(g => new { g.Key.BusinessId, g.Key.SellerRole, g.Key.CategoryId, Count = g.Count() })
            .ToArrayAsync(token);
        var idsToCheck = groups.Select(g => g.BusinessId).Distinct().ToArray();
        var sellers = (await visible.FindAsync(idsToCheck, member.Id, token)).ToDictionary(s => (s.Id, s.Role));
        Dictionary<Guid, int> counts = [];
        foreach (var group in groups)
        {
            if (!sellers.ContainsKey((group.BusinessId, group.SellerRole)) ||
                !categories.TryGetValue(group.CategoryId, out var leaf))
                continue;
            foreach (var node in Ancestors(leaf, categories))
                counts[node.Id] = counts.GetValueOrDefault(node.Id) + group.Count;
        }
        if (input.Category is { } category)
        {
            var ids = paths.Where(path => path.Chain.Any(c => c.Id == category)).Select(path => path.Id).ToArray();
            products = products.Where(p => ids.Contains(p.CategoryId));
        }
        if (input.Moq is { } limit)
            products = products.Where(p => p.MinimumOrderQuantity <= limit);
        if (input.Stock is { } stock)
            products = stock == "available" ? products.Where(p => p.Available > p.Reserved)
                : products.Where(p => p.Available == p.Reserved);
        if (input.Seller is { } seller)
        {
            var kind = Enum.Parse<CommerceRole>(seller);
            products = products.Where(p => p.SellerRole == kind);
        }
        if (input.County is { } county)
            products = products.Where(p => db.DeliverySettings.Any(s => s.BusinessId == p.BusinessId &&
                (county == "collection" ? s.Collection : s.Fees.Any(f => f.County == county))));
        var query = input.Q?.Trim() ?? "";
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct())
        {
            products = products.Where(p => p.Name.Contains(term) || p.Description.Contains(term) ||
                (p.Brand != null && p.Brand.Contains(term)) || (p.Tags != null && p.Tags.Contains(term)) ||
                p.Category.Name.Contains(term));
        }

        // Restrict candidates in SQL. Use the same price calculation as detail and previews
        // before sorting and paging, so a change of role can change both order and page count.
        var candidates = await products.Include(p => p.Tiers.Where(t => t.Role == null || t.Role == role))
            .Select(p => new
            {
                Product = p,
                ImageId = p.Images.OrderBy(i => i.Position).Select(i => i.Id).First()
            }).ToArrayAsync(token);
        var ratingOf = await ratings.SummarizeSellersAsync([.. sellers.Keys.Select(key => key.Id).Distinct()], token);
        DateOnly today = Ireland.Today(clock);
        List<SearchCard> matches = [];
        foreach (var (product, imageId) in candidates.Select(c => (c.Product, c.ImageId)))
        {
            if (!sellers.TryGetValue((product.BusinessId, product.SellerRole), out var business))
                continue;
            var price = ProductPricing.Quote(product, role, product.MinimumOrderQuantity, business.IsNotVatRegistered, today);
            decimal? rating = ratingOf.GetValueOrDefault((business.Id, business.Role))?.Average;
            if (price.UnitPrice < input.Min || price.UnitPrice > input.Max ||
                (input.Rating is { } minimum && !(rating >= minimum)))
                continue;
            matches.Add(new SearchCard(product.Id, product.Name, imageId, business.Name, business.Role, rating,
                price.UnitPrice, price.VatLabel, price.Sale, product.Unit, product.MinimumOrderQuantity,
                product.StockStatus, product.PublishedAtUtc));
        }

        var sorted = input.Sort switch
        {
            "price" => matches.OrderBy(p => p.UnitPrice),
            "highest" => matches.OrderByDescending(p => p.UnitPrice),
            "rating" => matches.OrderByDescending(p => p.Rating),
            "newest" => matches.OrderByDescending(p => p.PublishedAtUtc),
            _ => matches.OrderByDescending(p => p.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
        };
        const int size = 24;
        int number = input.Number ?? 1;
        return Results.Ok(new
        {
            Products = sorted.ThenBy(p => p.Name).ThenBy(p => p.Id).Skip((number - 1) * size).Take(size).ToArray(),
            Total = matches.Count, HasMore = number * size < matches.Count, Counties = DeliveryEndpoints.Counties,
            Categories = paths.Select(path => new
            {
                path.Id, Name = path.Chain[^1].Name, ParentId = path.Chain[^1].ParentId,
                Count = counts.GetValueOrDefault(path.Id), Path = string.Join(" / ", path.Chain.Select(c => c.Name))
            })
                .OrderBy(c => c.Path)
        });
    }

    internal static Category[] Ancestors(Category category, Dictionary<Guid, Category> categories)
    {
        Stack<Category> chain = new();
        chain.Push(category);
        while (category.ParentId is { } parent)
        {
            category = categories[parent];
            chain.Push(category);
        }
        return chain.ToArray();
    }
}
