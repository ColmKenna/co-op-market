using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record DraftRequest(
    string? Name, string? Sku, string? Description, string? Unit, int MinimumOrderQuantity,
    Guid? CategoryId, string? NewCategory, bool PublishOnCompletion, string? Version = null,
    string? Brand = null, string? Tags = null, string? Highlights = null, string? Specifications = null,
    bool IsFinalSale = false)
{
    public Dictionary<string, string[]> Validate()
    {
        Dictionary<string, string[]> errors = [];
        Check(Name, "name", "a product name", Product.NameLimit);
        Check(Sku, "sku", "a SKU", Product.SkuLimit);
        Check(Description, "description", "a description", Product.DescriptionLimit);
        Check(Unit, "unit", "a unit of measure", Product.UnitLimit);
        if (Brand?.Trim().Length > Product.BrandLimit)
            errors["brand"] = [$"Use up to {Product.BrandLimit} characters."];
        if (Tags?.Trim().Length > Product.TagsLimit)
            errors["tags"] = [$"Use up to {Product.TagsLimit} characters."];
        if (Highlights?.Trim().Length > Product.HighlightsLimit)
            errors["highlights"] = [$"Use up to {Product.HighlightsLimit} characters."];
        if (Specifications?.Trim().Length > Product.SpecificationsLimit)
            errors["specifications"] = [$"Use up to {Product.SpecificationsLimit} characters."];
        if (MinimumOrderQuantity < 1)
            errors["minimumOrderQuantity"] = ["Enter a minimum order quantity of at least 1."];
        if (CategoryId is null && string.IsNullOrWhiteSpace(NewCategory))
            errors["categoryId"] = ["Choose a category or create one."];
        if (NewCategory?.Trim().Length > Category.NameLimit)
            errors["newCategory"] = [$"Use up to {Category.NameLimit} characters."];
        return errors;

        void Check(string? value, string key, string label, int limit)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > limit)
                errors[key] = [$"Enter {label} of up to {limit} characters."];
        }
    }
}

internal static class CatalogueEndpoints
{
    public static void MapCatalogueEndpoints(this IEndpointRouteBuilder app)
    {
        BuyerCatalogue.Map(app);
        RouteGroupBuilder seller = app.MapGroup("/api/v1/catalogue/me")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)
            .WithTags(CatalogueModule.Name);

        // Salespeople can work on the products of a wholesaler they represent, but not on how it delivers.
        RouteGroupBuilder manager = app.MapGroup("/api/v1/catalogue/me")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Salesperson)
            .WithTags(CatalogueModule.Name);
        manager.MapGet("/products", ListAsync);
        manager.MapPost("/products", CreateAsync);
        manager.MapPut("/products/{id:guid}", EditAsync);
        ProductChanges.Map(manager);
        PriceEndpoints.Map(manager);
        InventoryEndpoints.Map(manager);
        seller.MapGet("/low-stock", InventoryEndpoints.FindLowStockAsync);
        DeliveryEndpoints.Map(seller);
    }

    private static async Task<IResult> ListAsync(
        Guid? business, HttpContext context, SellerCatalogues catalogues, CatalogueDbContext db, CancellationToken token)
    {
        if (await catalogues.FindAsync(context, business, token) is not { } catalogue)
            return Results.Forbid();

        CommerceRole role = catalogue.SellerRole;
        Guid? businessId = catalogue.Business?.Id;
        var products = await db.Products.AsNoTracking()
            .Where(p => p.BusinessId == businessId && p.SellerRole == role)
            .OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Sku)
            .Select(p => new
            {
                p.Id, p.Name, p.Sku, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Version, p.Sellable, p.StockStatus,
                ImageIds = p.Images.OrderBy(i => i.Position).Select(i => i.Id).ToArray(), p.Unit, p.MinimumOrderQuantity, p.IsFinalSale, p.CategoryId,
                State = p.State.ToString(), p.PublishOnCompletion
            }).ToArrayAsync(token);

        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, token);
        string PathFor(Category category)
        {
            var names = new Stack<string>();
            names.Push(category.Name);
            while (category.ParentId is { } parent)
            {
                category = categories[parent];
                names.Push(category.Name);
            }
            return string.Join(" / ", names);
        }

        return Results.Ok(new
        {
            complete = catalogue.Business?.IsComplete ?? false,
            represents = catalogue.IsOwner ? null : catalogue.Business?.Name,
            products,
            categories = categories.Values.Select(c => new { c.Id, Path = PathFor(c) }).OrderBy(c => c.Path)
        });
    }

    private static Task<IResult> CreateAsync(
        Guid? business, DraftRequest input, HttpContext context, SellerCatalogues catalogues, ProductChanges changes,
        ICommerceDirectory commerce, CatalogueDbContext db, CategoryTreeCache categories, TimeProvider clock, CancellationToken token) =>
        SaveAsync(null, business, input, context, catalogues, changes, commerce, db, categories, clock, token);

    private static async Task<IResult> EditAsync(
        Guid id, DraftRequest input, HttpContext context, SellerCatalogues catalogues, ProductChanges changes,
        ICommerceDirectory commerce, CatalogueDbContext db, CategoryTreeCache categories, TimeProvider clock, CancellationToken token) =>
        await db.Products.Where(p => p.Id == id).Select(p => (Guid?)p.BusinessId).SingleOrDefaultAsync(token) is { } business
            ? await SaveAsync(id, business, input, context, catalogues, changes, commerce, db, categories, clock, token)
            : Results.Forbid();

    private static async Task<IResult> SaveAsync(Guid? productId, Guid? businessId,
        DraftRequest input, HttpContext context, SellerCatalogues catalogues, ProductChanges changes,
        ICommerceDirectory commerce, CatalogueDbContext db, CategoryTreeCache categories, TimeProvider clock, CancellationToken token)
    {
        if (await catalogues.FindAsync(context, businessId, token) is not { } catalogue)
            return Results.Forbid();
        CommerceRole role = catalogue.SellerRole;

        Dictionary<string, string[]> errors = input.Validate();
        if (input.CategoryId is { } id && !await db.Categories.AnyAsync(c => c.Id == id, token))
            errors["categoryId"] = ["Choose an existing category."];
        if (errors.Count != 0)
            return Results.ValidationProblem(errors);

        SellerBusiness business = catalogue.Business ?? await commerce.EnsureBusinessAsync(catalogue.MemberId, token);

        string sku = input.Sku!.Trim();
        string? newCategoryName = input.NewCategory?.Trim();
        for (int attempt = 0; ; attempt++)
        {
            (Product? product, IResult? resolutionError) = await ResolveProductAsync(
                productId, input, sku, business.Id, role, db, clock, token);
            if (resolutionError is not null)
                return resolutionError;

            if (await db.Products.AnyAsync(p => p.BusinessId == business.Id && p.Sku == sku && p.Id != product!.Id, token))
            {
                errors["sku"] = ["This SKU is already in your business catalogue."];
                return Results.ValidationProblem(errors);
            }

            Guid categoryId = await ResolveCategoryIdAsync(input.CategoryId, newCategoryName, db, token);
            ApplyProductFields(product!, input, sku, categoryId, business.IsComplete);
            changes.Record(product!, catalogue.MemberId, productId is null ? ProductChangeKind.Created : ProductChangeKind.DetailsChanged);
            try
            {
                bool createdCategory = db.ChangeTracker.Entries<Category>().Any(c => c.State == EntityState.Added);
                await db.SaveChangesAsync(token);
                if (createdCategory)
                    categories.Invalidate();
                return Results.Ok(new { product!.Id });
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict();
            }
            catch (DbUpdateException error) when (attempt < 2 && SqlErrorChecks.IsDuplicateIndexKey(error))
            {
                // A concurrent save may have claimed this SKU or created the same category.
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task<(Product? Product, IResult? Error)> ResolveProductAsync(
        Guid? productId, DraftRequest input, string sku, Guid businessId, CommerceRole role,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (productId is { } existingId)
        {
            if (await db.Products.SingleOrDefaultAsync(p => p.Id == existingId &&
                    p.BusinessId == businessId && p.SellerRole == role, token) is not { } found)
                return (null, Results.Forbid());
            if (!ProductChanges.MatchesVersion(found, input.Version))
                return (null, Results.Conflict());
            return (found, null);
        }

        Product created = new()
        {
            Id = Guid.NewGuid(), BusinessId = businessId, SellerRole = role, CreatedAtUtc = clock.GetUtcNow(),
            Name = input.Name!.Trim(), Description = input.Description!.Trim(), Sku = sku, Unit = input.Unit!.Trim()
        };
        db.Products.Add(created);
        return (created, null);
    }

    private static async Task<Guid> ResolveCategoryIdAsync(
        Guid? parentCategoryId, string? newCategoryName, CatalogueDbContext db, CancellationToken token)
    {
        if (string.IsNullOrEmpty(newCategoryName))
            return parentCategoryId!.Value;

        Category? category = await db.Categories.SingleOrDefaultAsync(
            c => c.ParentId == parentCategoryId && c.Name == newCategoryName, token);
        if (category is null)
        {
            category = new Category { Id = Guid.NewGuid(), Name = newCategoryName, ParentId = parentCategoryId };
            db.Categories.Add(category);
        }
        return category.Id;
    }

    private static void ApplyProductFields(
        Product product, DraftRequest input, string sku, Guid categoryId, bool businessIsComplete)
    {
        product.Name = input.Name!.Trim();
        product.Description = input.Description!.Trim();
        product.Sku = sku;
        product.Brand = input.Brand?.Trim();
        product.Tags = input.Tags?.Trim();
        product.Highlights = input.Highlights?.Trim();
        product.Specifications = input.Specifications?.Trim();
        product.Unit = input.Unit!.Trim();
        product.MinimumOrderQuantity = input.MinimumOrderQuantity;
        product.IsFinalSale = input.IsFinalSale;
        product.CategoryId = categoryId;
        product.PublishOnCompletion = product.State == ProductState.Draft && !businessIsComplete && input.PublishOnCompletion;
    }
}
