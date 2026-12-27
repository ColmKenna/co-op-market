using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record DraftRequest(
    string? Name, string? Sku, string? Description, string? Unit, int MinimumOrderQuantity,
    Guid? CategoryId, string? NewCategory, bool PublishOnCompletion)
{
    public Dictionary<string, string[]> Validate()
    {
        Dictionary<string, string[]> errors = [];
        Check(Name, "name", "a product name", Product.NameLimit);
        Check(Sku, "sku", "a SKU", Product.SkuLimit);
        Check(Description, "description", "a description", Product.DescriptionLimit);
        Check(Unit, "unit", "a unit of measure", Product.UnitLimit);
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
        RouteGroupBuilder seller = app.MapGroup("/api/v1/catalogue/me")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)
            .WithTags(CatalogueModule.Name);

        seller.MapGet("/products", ListAsync);
        seller.MapPost("/products", CreateAsync);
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
                p.Id, p.Name, p.Sku, p.Unit, p.MinimumOrderQuantity, p.CategoryId,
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

    private static async Task<IResult> CreateAsync(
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

        SellerBusiness business = await commerce.EnsureBusinessAsync(member.Id, token);
        if (business.IsHidden)
            return Results.Forbid();

        string sku = input.Sku!.Trim();
        string? name = input.NewCategory?.Trim();
        for (int attempt = 0; ; attempt++)
        {
            if (await db.Products.AnyAsync(p => p.BusinessId == business.Id && p.Sku == sku, token))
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

            var product = new Product
            {
                Id = Guid.NewGuid(), BusinessId = business.Id, SellerRole = role, CreatedAtUtc = clock.GetUtcNow(),
                Name = input.Name!.Trim(), Description = input.Description!.Trim(), Sku = sku, Unit = input.Unit!.Trim(),
                MinimumOrderQuantity = input.MinimumOrderQuantity, CategoryId = categoryId!.Value,
                PublishOnCompletion = !business.IsComplete && input.PublishOnCompletion
            };
            db.Products.Add(product);
            try
            {
                await db.SaveChangesAsync(token);
                return Results.Ok(new { product.Id });
            }
            catch (DbUpdateException error) when (attempt < 2 && SqlErrorChecks.IsDuplicateIndexKey(error))
            {
                // A concurrent save may have claimed this SKU or created the same category.
                db.ChangeTracker.Clear();
            }
        }
    }
}
