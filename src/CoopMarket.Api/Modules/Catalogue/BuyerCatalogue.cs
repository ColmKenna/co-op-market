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

internal sealed record SearchCard(Guid Id, string Name, Guid ImageId, string Seller, CommerceRole SellerRole,
    decimal? Rating, decimal UnitPrice, string VatLabel, bool Sale, string Unit, int MinimumOrderQuantity,
    string StockStatus, DateTimeOffset? PublishedAtUtc);

internal static class BuyerCatalogue
{
    private const int PageSize = 24;
    private sealed record SellerFilter(Guid Id, string Name, bool Previous);
    private sealed record SellerKey(Guid BusinessId, int SellerRole, bool NoVat, [property: Precision(9, 4)] decimal? Rating);

    internal sealed class PricedProduct
    {
        public required Product Product { get; init; }
        public decimal? Rating { get; init; }
        public decimal Price { get; init; }
    }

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
        group.MapPost("/categories/{id:guid}/visits", VisitAsync)
            .RequireCommerceRole(CommerceRole.Customer, CommerceRole.Retailer);
        ProductDetails.Map(group);
        RestockEndpoints.Map(group);
        group.MapGet("/products/{id:guid}/images/{imageId:guid}", ImageAsync);
    }

    internal static IQueryable<Product> Published(CatalogueDbContext db) =>
        db.Products.AsNoTracking().Where(p => p.State == ProductState.Active && p.UnitPrice != null && p.Images.Any());

    internal static IQueryable<Product> FromSellers(IQueryable<Product> products, IEnumerable<VisibleSeller> sellers)
    {
        var ids = sellers.ToLookup(s => s.Role, s => s.Id);
        Guid[] wholesalers = [.. ids[CommerceRole.Wholesaler]];
        Guid[] retailers = [.. ids[CommerceRole.Retailer]];
        return products.Where(p => (p.SellerRole == CommerceRole.Wholesaler && wholesalers.Contains(p.BusinessId)) ||
            (p.SellerRole == CommerceRole.Retailer && retailers.Contains(p.BusinessId)));
    }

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

    // Expanding a branch on the homepage does not issue a catalogue search.
    private static async Task<IResult> VisitAsync(Guid id, HttpContext context, CatalogueDbContext db,
        BuyerSellers visible, IMemberDirectory members, CategoryTreeCache tree, CancellationToken token)
    {
        if (context.GetActiveCommerceRole() is not { } role || await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        var browse = await BrowseAsync(VisibleForRole(db, role), db, visible, tree, member.Id, token);
        if (!browse.Counts.ContainsKey(id))
            return Results.NotFound();
        await CategoryHistory.RecordAsync(db, member.Id, role, id, token);
        return Results.NoContent();
    }

    private static async Task<IResult> SearchAsync([AsParameters] SearchInput input, HttpContext context,
        CatalogueDbContext db, BuyerSellers visible, IRatings ratings, IMemberDirectory members, TimeProvider clock,
        CategoryTreeCache tree, BuyerAccounts accounts, CancellationToken token)
    {
        if (context.GetActiveCommerceRole() is not { } role || await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (input.ValidationErrors() is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);

        var products = VisibleForRole(db, role);
        var (groups, sellers, categories, counts) = await BrowseAsync(
            products, db, visible, tree, member.Id, token);
        var paths = categories.Values.Select(c => new CategoryPath(c.Id, Ancestors(c, categories))).ToArray();

        var ranks = await CategoryHistory.RankRootsAsync(db, paths, token);
        HashSet<Guid> previous = await accounts.PreviousSellersAsync(member.Id, role, token);
        SellerFilter[] options =
        [
            .. groups.Where(g => sellers.ContainsKey((g.BusinessId, g.SellerRole)))
                .DistinctBy(g => g.BusinessId)
                .Select(g => new SellerFilter(g.BusinessId, sellers[(g.BusinessId, g.SellerRole)].Name, previous.Contains(g.BusinessId)))
                .OrderByDescending(s => s.Previous).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id)
        ];

        string query = input.Q?.Trim() ?? "";
        var filtered = ApplyFilters(products, input, query, paths, db);
        var ratingOf = await ratings.SummarizeSellersAsync([.. sellers.Keys.Select(key => key.Id).Distinct()], token);
        var eligible = sellers.Keys.Select(key => new SellerKey(key.Id, (int)key.Role, sellers[key].IsNotVatRegistered,
                ratingOf.GetValueOrDefault(key)?.Average))
            .Where(s => input.Rating is null || s.Rating >= input.Rating).ToArray();
        int number = input.Number ?? 1;
        if (eligible.Length == 0)
            return Results.Ok(SearchPage([], 0, number, paths, counts, ranks, options));

        DateOnly today = Ireland.Today(clock);
        var (page, total) = await PageAsync(db, filtered, eligible, input, role, today, token);
        var candidates = await ReadCandidatesAsync(page, db, role, token);
        var matches = BuildSearchCards(candidates, sellers, ratingOf, input, role, today);
        if (role is CommerceRole.Customer or CommerceRole.Retailer &&
            number == 1 && input.Category is { } category && counts.GetValueOrDefault(category) > 0)
            await CategoryHistory.RecordAsync(db, member.Id, role, category, token);
        return Results.Ok(SearchPage([.. matches], total, number, paths, counts, ranks, options));
    }

    private static async Task<(IQueryable<Product> Page, int Total)> PageAsync(
        CatalogueDbContext db, IQueryable<Product> filtered, SellerKey[] eligible, SearchInput input,
        CommerceRole role, DateOnly today, CancellationToken token)
    {
        // Keep role and business together. Separate IN lists could expose a product in a hidden seller role.
        string json = JsonSerializer.Serialize(eligible);
        var keys = db.Database.SqlQuery<SellerKey>($"""
            SELECT BusinessId, SellerRole, NoVat, Rating FROM OPENJSON({json})
            WITH (BusinessId uniqueidentifier, SellerRole int, NoVat bit, Rating decimal(9,4))
            """);
        var visible = from p in filtered
                      join s in keys on new { p.BusinessId, SellerRole = (int)p.SellerRole } equals new { s.BusinessId, s.SellerRole }
                      select new { Product = p, s.Rating, s.NoVat };

        // Mirror ProductPricing.Quote at the minimum quantity. Role schedules start at one
        // and supersede all standard tiers. SQL Server ROUND rounds midpoints away from zero.
        var priced = from row in visible
                     let product = row.Product
                     let tier = product.Tiers
                         .Where(t => (t.Role == role || t.Role == null) && t.Quantity <= product.MinimumOrderQuantity)
                         .OrderByDescending(t => t.Role != null).ThenByDescending(t => t.Quantity)
                         .Select(t => (decimal?)t.Price).FirstOrDefault() ?? product.UnitPrice!.Value
                     let price = product.SaleFrom <= today && product.SaleUntil >= today && product.SalePrice < tier
                         ? product.SalePrice.Value : tier
                     select new PricedProduct
                     {
                         Product = product, Rating = row.Rating,
                         Price = role == CommerceRole.Customer && !row.NoVat
                             ? Math.Round(price * (1m + product.VatRate / 100m), 2) : price
                     };

        if (input.Min is { } min)
            priced = priced.Where(row => row.Price >= min);
        if (input.Max is { } max)
            priced = priced.Where(row => row.Price <= max);
        int total = await priced.CountAsync(token);
        return (OrderPage(priced, input), total);
    }

    internal static IQueryable<Product> OrderPage(IQueryable<PricedProduct> priced, SearchInput input)
    {
        string query = input.Q?.Trim() ?? "";
        var ordered = input.Sort switch
        {
            "price" => priced.OrderBy(row => row.Price),
            "highest" => priced.OrderByDescending(row => row.Price),
            "newest" => priced.OrderByDescending(row => row.Product.PublishedAtUtc),
            "rating" => priced.OrderByDescending(row => row.Rating),
            _ => priced.OrderByDescending(row => row.Product.Name == query)
                .ThenByDescending(row => row.Product.Name.Contains(query))
        };
        // SQL Server orders uniqueidentifier differently from Guid.CompareTo.
        var page = ordered.ThenBy(row => row.Product.Name).ThenBy(row => row.Product.Id.ToString())
            .Skip(((input.Number ?? 1) - 1) * PageSize).Take(PageSize);
        return page.Select(row => row.Product);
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

    internal sealed record BrowseData(ProductGroup[] Groups,
        Dictionary<(Guid Id, CommerceRole Role), VisibleSeller> Sellers,
        IReadOnlyDictionary<Guid, Category> Categories, Dictionary<Guid, int> Counts);

    internal static async Task<BrowseData> BrowseAsync(IQueryable<Product> products, CatalogueDbContext db,
        BuyerSellers visible, CategoryTreeCache tree, Guid memberId, CancellationToken token)
    {
        // Count before applying search filters. A product contributes once to every ancestor.
        var groups = await products.GroupBy(p => new { p.BusinessId, p.SellerRole, p.CategoryId })
            .Select(g => new ProductGroup(g.Key.BusinessId, g.Key.SellerRole, g.Key.CategoryId, g.Count()))
            .ToArrayAsync(token);
        var idsToCheck = groups.Select(g => g.BusinessId).Distinct().ToArray();
        var sellers = (await visible.FindAsync(idsToCheck, memberId, token)).ToDictionary(s => (s.Id, s.Role));
        // Never look up an ID from the request here. An unknown one would read every category again each time.
        var categories = await tree.GetAsync(db, null, token);
        if (groups.FirstOrDefault(g => !categories.ContainsKey(g.CategoryId)) is { } missing)
            categories = await tree.GetAsync(db, missing.CategoryId, token);
        return new BrowseData(groups, sellers, categories, CountByCategory(groups, sellers, categories));
    }

    internal static IQueryable<Product> VisibleForRole(CatalogueDbContext db, CommerceRole role) =>
        Published(db).Where(p => p.Available > p.Reserved || (!p.AutoHide && role != CommerceRole.Customer));

    internal static Dictionary<Guid, int> CountByCategory(
        IEnumerable<ProductGroup> groups,
        IReadOnlyDictionary<(Guid, CommerceRole), VisibleSeller> sellers,
        IReadOnlyDictionary<Guid, Category> categories)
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
        if (input.Business is { Length: > 0 } businesses)
            products = products.Where(p => businesses.Contains(p.BusinessId));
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

    private static object SearchPage(SearchCard[] page, int total, int number, CategoryPath[] paths,
        Dictionary<Guid, int> counts, Dictionary<Guid, int> ranks, SellerFilter[] options)
    {
        return new
        {
            Products = page,
            Total = total,
            HasMore = number * PageSize < total,
            Counties = DeliveryEndpoints.Counties,
            Sellers = options,
            Categories = paths.Select(path => new
            {
                path.Id,
                Name = path.Chain[^1].Name,
                ParentId = path.Chain[^1].ParentId,
                PopularityRank = ranks.GetValueOrDefault(path.Id),
                Count = counts.GetValueOrDefault(path.Id),
                Path = string.Join(" / ", path.Chain.Select(c => c.Name))
            }).OrderBy(c => c.Path)
        };
    }

    /// <summary>A category's name after those of the categories it is in, as people read it.</summary>
    internal static string PathOf(Category category, IReadOnlyDictionary<Guid, Category> categories) =>
        string.Join(" / ", Ancestors(category, categories).Select(c => c.Name));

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
