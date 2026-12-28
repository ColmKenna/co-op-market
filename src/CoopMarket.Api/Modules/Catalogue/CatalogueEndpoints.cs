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

        seller.MapGet("/products", ListAsync);
        seller.MapPost("/products", CreateAsync);
        seller.MapPut("/products/{id:guid}", EditAsync);
        ProductChanges.Map(seller);
        PriceEndpoints.Map(seller);
        InventoryEndpoints.Map(seller);
        DeliveryEndpoints.Map(seller);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, IMemberDirectory members, ICommerceDirectory commerce,
        CatalogueDbContext db, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        SellerBusiness? business = await commerce.FindBusinessAsync(member.Id, token);
        if (business is { IsHidden: true })
            return Results.Forbid();

        CommerceRole? role = context.GetActiveCommerceRole();
        Guid? businessId = business?.Id;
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
            complete = business?.IsComplete ?? false,
            products,
            categories = categories.Values.Select(c => new { c.Id, Path = PathFor(c) }).OrderBy(c => c.Path)
        });
    }

    private static Task<IResult> CreateAsync(
        DraftRequest input, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token) =>
        SaveAsync(null, input, context, members, commerce, db, clock, token);

    private static Task<IResult> EditAsync(
        Guid id, DraftRequest input, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token) =>
        SaveAsync(id, input, context, members, commerce, db, clock, token);

    private static async Task<IResult> SaveAsync(Guid? productId,
        DraftRequest input, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member ||
            context.GetActiveCommerceRole() is not { } role)
            return Results.Forbid();

        Dictionary<string, string[]> errors = input.Validate();
        if (input.CategoryId is { } id && !await db.Categories.AnyAsync(c => c.Id == id, token))
            errors["categoryId"] = ["Choose an existing category."];
        if (errors.Count != 0)
            return Results.ValidationProblem(errors);

        SellerBusiness? business = productId is null
            ? await commerce.EnsureBusinessAsync(member.Id, token)
            : await commerce.FindBusinessAsync(member.Id, token);
        if (business is not { IsHidden: false })
            return Results.Forbid();

        string sku = input.Sku!.Trim();
        string? name = input.NewCategory?.Trim();
        for (int attempt = 0; ; attempt++)
        {
            Product product;
            if (productId is { } existingId)
            {
                if (await db.Products.SingleOrDefaultAsync(p => p.Id == existingId &&
                        p.BusinessId == business.Id && p.SellerRole == role, token) is not { } found)
                    return Results.Forbid();
                if (Convert.ToBase64String(found.Version) != input.Version)
                    return Results.Conflict();
                product = found;
            }
            else
            {
                product = new Product
                {
                    Id = Guid.NewGuid(), BusinessId = business.Id, SellerRole = role, CreatedAtUtc = clock.GetUtcNow(),
                    Name = input.Name!.Trim(), Description = input.Description!.Trim(), Sku = sku, Unit = input.Unit!.Trim()
                };
                db.Products.Add(product);
            }
            if (await db.Products.AnyAsync(p => p.BusinessId == business.Id && p.Sku == sku && p.Id != product.Id, token))
            {
                errors["sku"] = ["This SKU is already in your business catalogue."];
                return Results.ValidationProblem(errors);
            }

            Guid? categoryId = input.CategoryId;
            if (!string.IsNullOrEmpty(name))
            {
                Category? category = await db.Categories.SingleOrDefaultAsync(
                    c => c.ParentId == input.CategoryId && c.Name == name, token);
                if (category is null)
                {
                    category = new Category { Id = Guid.NewGuid(), Name = name, ParentId = input.CategoryId };
                    db.Categories.Add(category);
                }
                categoryId = category.Id;
            }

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
            product.CategoryId = categoryId!.Value;
            product.PublishOnCompletion = product.State == ProductState.Draft && !business.IsComplete && input.PublishOnCompletion;
            try
            {
                await db.SaveChangesAsync(token);
                return Results.Ok(new { product.Id });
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
}
