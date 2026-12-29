using System.Diagnostics;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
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
        CheckRequired(Name, "name", "a product name", Product.NameLimit);
        CheckRequired(Sku, "sku", "a SKU", Product.SkuLimit);
        CheckRequired(Description, "description", "a description", Product.DescriptionLimit);
        CheckRequired(Unit, "unit", "a unit of measure", Product.UnitLimit);
        CheckOptionalLength(Brand, "brand", Product.BrandLimit);
        CheckOptionalLength(Tags, "tags", Product.TagsLimit);
        CheckOptionalLength(Highlights, "highlights", Product.HighlightsLimit);
        CheckOptionalLength(Specifications, "specifications", Product.SpecificationsLimit);
        if (MinimumOrderQuantity < 1)
            errors["minimumOrderQuantity"] = ["Enter a minimum order quantity of at least 1."];
        if (CategoryId is null && string.IsNullOrWhiteSpace(NewCategory))
            errors["categoryId"] = ["Choose a category or create one."];
        CheckOptionalLength(NewCategory, "newCategory", Category.NameLimit);
        return errors;

        void CheckRequired(string? value, string key, string label, int limit)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > limit)
                errors[key] = [$"Enter {label} of up to {limit} characters."];
        }

        void CheckOptionalLength(string? value, string key, int limit)
        {
            if (value?.Trim().Length > limit)
                errors[key] = [$"Use up to {limit} characters."];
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

    internal static async Task<IResult> CreateAsync(
        Guid? business, DraftRequest input, HttpContext context, ProductMutations mutations, CancellationToken token) =>
        ToHttpResult(await mutations.CreateAsync(business, input, context, token));

    internal static async Task<IResult> EditAsync(
        Guid id, DraftRequest input, HttpContext context, ProductMutations mutations, CancellationToken token) =>
        ToHttpResult(await mutations.EditAsync(id, input, context, token));

    private static IResult ToHttpResult(ProductSaveResult result) => result.Status switch
    {
        ProductSaveStatus.Ok => Results.Ok(new { Id = result.Id!.Value }),
        ProductSaveStatus.Forbid => Results.Forbid(),
        ProductSaveStatus.Conflict => Results.Conflict(),
        ProductSaveStatus.ValidationError => Results.ValidationProblem(result.Errors!),
        _ => throw new UnreachableException()
    };
}
