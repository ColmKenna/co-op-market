using System.Text.Json;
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
    private static readonly string[] ValidSellers = ["Wholesaler", "Retailer"];
    private static readonly string[] ValidStockValues = ["available", "out"];
    private static readonly string[] ValidSorts = ["relevance", "price", "highest", "rating", "newest"];

    public Dictionary<string, string[]> ValidationErrors()
    {
        Dictionary<string, string[]> errors = [];
        if (Q?.Length > 160)
            errors["q"] = ["Shorten your search to 160 characters or fewer."];
        if (Min < 0)
            errors["min"] = ["Enter a minimum price of €0 or more."];
        if (Max < 0)
            errors["max"] = ["Enter a maximum price of €0 or more."];
        if (Min > Max && Max >= 0)
        {
            errors["min"] = ["Enter a minimum price no higher than the maximum price."];
            errors["max"] = ["Enter a maximum price at least as high as the minimum price."];
        }
        if (Moq < 1)
            errors["moq"] = ["Enter a whole number of 1 or more."];
        if (Rating is < 1 or > 5)
            errors["rating"] = ["Choose a rating from 1 to 5 stars."];
        if (Seller is not null && !ValidSellers.Contains(Seller))
            errors["seller"] = ["Choose Wholesaler, Retailer or All sellers."];
        if (Stock is not null && !ValidStockValues.Contains(Stock))
            errors["stock"] = ["Choose In stock, Out of stock or Any stock status."];
        if (County is not null && County != "collection" && !DeliveryEndpoints.Counties.Contains(County))
            errors["county"] = ["Choose a listed county, Collection or Any region."];
        if (Sort is not null && !ValidSorts.Contains(Sort))
            errors["sort"] = ["Choose a sort order from the list."];
        if (Number is < 1 or > 1_000_000)
            errors["number"] = ["Choose a page from 1 to 1,000,000."];
        return errors;
    }
}

internal sealed record SearchCard(Guid Id, string Name, Guid ImageId, string Seller, CommerceRole SellerRole,
    decimal? Rating, decimal UnitPrice, string VatLabel, bool Sale, string Unit, int MinimumOrderQuantity,
    string StockStatus, DateTimeOffset? PublishedAtUtc);

internal static class BuyerCatalogue
{
    private const int PageSize = 24;
    private sealed record SellerKey(Guid BusinessId, int SellerRole, [property: Precision(9, 4)] decimal? Rating);

    internal sealed record CategoryPath(Guid Id, Category[] Chain);
    internal sealed record ProductGroup(Guid BusinessId, CommerceRole SellerRole, Guid CategoryId, int Count);
    internal sealed record ProductCandidate(Product Product, Guid ImageId);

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
        var item = await db.Products.AsNoTracking()
            .Where(p => p.Id == id && p.State == ProductState.Active && p.UnitPrice != null)
            .Select(p => new { p.BusinessId, p.SellerRole })
            .SingleOrDefaultAsync(token);
        if (item is null || !(await sellers.FindAsync([item.BusinessId], member.Id, token)).Any(s => s.Role == item.SellerRole))
            return Results.NotFound();
        return await ProductImageResponse.ReadAsync(db, context, id, imageId, token);
    }

    private static async Task<IResult> SearchAsync([AsParameters] SearchInput input, HttpContext context,
        CatalogueDbContext db, BuyerSellers visible, IRatings ratings, IMemberDirectory members, TimeProvider clock, CancellationToken token)
    {
        if (context.GetActiveCommerceRole() is not { } role || await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (input.ValidationErrors() is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);

        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, token);
        var paths = categories.Values.Select(c => new CategoryPath(c.Id, Ancestors(c, categories))).ToArray();
        var products = VisibleForRole(db, role);
        // Count before applying search filters. A product contributes once to every ancestor.
        var groups = await products.GroupBy(p => new { p.BusinessId, p.SellerRole, p.CategoryId })
            .Select(g => new ProductGroup(g.Key.BusinessId, g.Key.SellerRole, g.Key.CategoryId, g.Count()))
            .ToArrayAsync(token);
        var idsToCheck = groups.Select(g => g.BusinessId).Distinct().ToArray();
        var sellers = (await visible.FindAsync(idsToCheck, member.Id, token)).ToDictionary(s => (s.Id, s.Role));
        var counts = CountByCategory(groups, sellers, categories);

        string query = input.Q?.Trim() ?? "";
        var filtered = ApplyFilters(products, input, query, paths, db);
        var ratingOf = await ratings.SummarizeSellersAsync([.. sellers.Keys.Select(key => key.Id).Distinct()], token);
        var eligible = sellers.Keys.Select(key => new SellerKey(key.Id, (int)key.Role, ratingOf.GetValueOrDefault(key)?.Average))
            .Where(s => input.Rating is null || s.Rating >= input.Rating).ToArray();
        int number = input.Number ?? 1;
        if (eligible.Length == 0)
            return Results.Ok(SearchPage([], 0, number, paths, counts));

        // Keep role and business together. Separate IN lists could expose a product in a hidden seller role.
        string json = JsonSerializer.Serialize(eligible);
        var keys = db.Database.SqlQuery<SellerKey>($"""
            SELECT BusinessId, SellerRole, Rating FROM OPENJSON({json})
            WITH (BusinessId uniqueidentifier, SellerRole int, Rating decimal(9,4))
            """);
        var visibleProducts = from p in filtered
                              join s in keys on new { p.BusinessId, SellerRole = (int)p.SellerRole } equals new { s.BusinessId, s.SellerRole }
                              select new { Product = p, s.Rating };

        bool needsPrices = input.Min.HasValue || input.Max.HasValue || input.Sort is "price" or "highest";
        int total = 0;
        if (!needsPrices)
        {
            total = await visibleProducts.CountAsync(token);
            var ordered = input.Sort switch
            {
                "newest" => visibleProducts.OrderByDescending(row => row.Product.PublishedAtUtc),
                "rating" => visibleProducts.OrderByDescending(row => row.Rating),
                _ => visibleProducts.OrderByDescending(row => row.Product.Name == query)
                    .ThenByDescending(row => row.Product.Name.Contains(query))
            };
            // SQL Server orders uniqueidentifier differently from Guid.CompareTo.
            visibleProducts = ordered.ThenBy(row => row.Product.Name).ThenBy(row => row.Product.Id.ToString())
                .Skip((number - 1) * PageSize).Take(PageSize);
        }

        var candidates = await ReadCandidatesAsync(visibleProducts.Select(row => row.Product), db, role, token);
        var matches = BuildSearchCards(candidates, sellers, ratingOf, input, role, Ireland.Today(clock));
        if (!needsPrices)
            return Results.Ok(SearchPage([.. matches], total, number, paths, counts));

        // Price breaks, VAT and sales use the exact same calculation as product details and checkout.
        return Results.Ok(BuildSearchResponse(SortCards(matches, input.Sort, query), matches.Count, number, paths, counts));
    }

    private static async Task<ProductCandidate[]> ReadCandidatesAsync(
        IQueryable<Product> query, CatalogueDbContext db, CommerceRole role, CancellationToken token)
    {
        var products = await query.Select(p => new Product
        {
            Id = p.Id, BusinessId = p.BusinessId, SellerRole = p.SellerRole, Name = p.Name, Unit = p.Unit,
            MinimumOrderQuantity = p.MinimumOrderQuantity, Available = p.Available, Reserved = p.Reserved,
            LowStockThreshold = p.LowStockThreshold, PublishedAtUtc = p.PublishedAtUtc,
            UnitPrice = p.UnitPrice, SaleFrom = p.SaleFrom, SaleUntil = p.SaleUntil, SalePrice = p.SalePrice,
            VatRate = p.VatRate, Description = "", Sku = ""
        }).ToArrayAsync(token);

        // A correlated image lookup in the page projection can run for every match before the sort.
        // Fetch it with the tiers only after SQL Server has returned the ordered product IDs.
        List<ProductCandidate> candidates = new(products.Length);
        foreach (var batch in products.Chunk(1000))
        {
            Guid[] ids = [.. batch.Select(p => p.Id)];
            var details = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
                .Select(p => new
                {
                    p.Id,
                    ImageId = p.Images.OrderBy(i => i.Position).Select(i => (Guid?)i.Id).FirstOrDefault(),
                    Tiers = p.Tiers.Where(t => t.Role == null || t.Role == role).ToArray()
                }).ToDictionaryAsync(p => p.Id, token);
            foreach (var product in batch)
            {
                if (!details.TryGetValue(product.Id, out var item) || item.ImageId is not { } imageId)
                    continue;
                product.Tiers.AddRange(item.Tiers);
                candidates.Add(new ProductCandidate(product, imageId));
            }
        }
        return [.. candidates];
    }

    private static IQueryable<Product> VisibleForRole(CatalogueDbContext db, CommerceRole role) =>
        Published(db).Where(p => p.Available > p.Reserved || (!p.AutoHide && role != CommerceRole.Customer));

    internal static Dictionary<Guid, int> CountByCategory(
        IEnumerable<ProductGroup> groups,
        IReadOnlyDictionary<(Guid, CommerceRole), VisibleSeller> sellers,
        Dictionary<Guid, Category> categories)
    {
        Dictionary<Guid, int> counts = [];
        foreach (var group in groups)
        {
            if (!sellers.ContainsKey((group.BusinessId, group.SellerRole)) ||
                !categories.TryGetValue(group.CategoryId, out var leaf))
                continue;
            foreach (var node in Ancestors(leaf, categories))
                counts[node.Id] = counts.GetValueOrDefault(node.Id) + group.Count;
        }
        return counts;
    }

    internal static IQueryable<Product> ApplyFilters(
        IQueryable<Product> products, SearchInput input, string query, CategoryPath[] paths, CatalogueDbContext? db)
    {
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
            products = ApplyCountyFilter(products, county, db!);
        return ApplyTextFilter(products, query);
    }

    private static IQueryable<Product> ApplyCountyFilter(IQueryable<Product> products, string county, CatalogueDbContext db) =>
        products.Where(p => db.DeliverySettings.Any(s => s.BusinessId == p.BusinessId &&
            (county == "collection" ? s.Collection : s.Fees.Any(f => f.County == county))));

    internal static IQueryable<Product> ApplyTextFilter(IQueryable<Product> products, string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct())
        {
            products = products.Where(p => p.Name.Contains(term) || p.Description.Contains(term) ||
                (p.Brand != null && p.Brand.Contains(term)) || (p.Tags != null && p.Tags.Contains(term)) ||
                p.Category.Name.Contains(term));
        }
        return products;
    }

    internal static List<SearchCard> BuildSearchCards(
        IEnumerable<ProductCandidate> candidates,
        IReadOnlyDictionary<(Guid, CommerceRole), VisibleSeller> sellers,
        IReadOnlyDictionary<(Guid BusinessId, CommerceRole Role), RatingSummary> ratingOf,
        SearchInput input, CommerceRole role, DateOnly today)
    {
        List<SearchCard> matches = [];
        foreach (var (product, imageId) in candidates)
        {
            if (!sellers.TryGetValue((product.BusinessId, product.SellerRole), out var business))
                continue;
            var price = ProductPricing.Quote(product, role, product.MinimumOrderQuantity, business.IsNotVatRegistered, today);
            decimal? rating = ratingOf.GetValueOrDefault((business.Id, business.Role))?.Average;
            if (!MatchesPriceAndRating(price.UnitPrice, rating, input))
                continue;
            matches.Add(new SearchCard(product.Id, product.Name, imageId, business.Name, business.Role, rating,
                price.UnitPrice, price.VatLabel, price.Sale, product.Unit, product.MinimumOrderQuantity,
                product.StockStatus, product.PublishedAtUtc));
        }
        return matches;
    }

    private static bool MatchesPriceAndRating(decimal unitPrice, decimal? rating, SearchInput input) =>
        !(unitPrice < input.Min || unitPrice > input.Max) &&
        (input.Rating is not { } minimum || rating >= minimum);

    internal static IOrderedEnumerable<SearchCard> SortCards(
        IReadOnlyList<SearchCard> matches, string? sort, string query) => sort switch
    {
        "price" => matches.OrderBy(p => p.UnitPrice),
        "highest" => matches.OrderByDescending(p => p.UnitPrice),
        "rating" => matches.OrderByDescending(p => p.Rating),
        "newest" => matches.OrderByDescending(p => p.PublishedAtUtc),
        _ => matches.OrderByDescending(p => p.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
    };

    internal static object BuildSearchResponse(
        IOrderedEnumerable<SearchCard> sorted, int total, int number,
        CategoryPath[] paths, Dictionary<Guid, int> counts)
    {
        var page = sorted.ThenBy(p => p.Name).ThenBy(p => p.Id).Skip((number - 1) * PageSize).Take(PageSize).ToArray();
        return SearchPage(page, total, number, paths, counts);
    }

    private static object SearchPage(SearchCard[] page, int total, int number, CategoryPath[] paths, Dictionary<Guid, int> counts)
    {
        return new
        {
            Products = page,
            Total = total,
            HasMore = number * PageSize < total,
            Counties = DeliveryEndpoints.Counties,
            Categories = paths.Select(path => new
            {
                path.Id,
                Name = path.Chain[^1].Name,
                ParentId = path.Chain[^1].ParentId,
                Count = counts.GetValueOrDefault(path.Id),
                Path = string.Join(" / ", path.Chain.Select(c => c.Name))
            }).OrderBy(c => c.Path)
        };
    }

    internal static Category[] Ancestors(Category category, IReadOnlyDictionary<Guid, Category> categories)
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
