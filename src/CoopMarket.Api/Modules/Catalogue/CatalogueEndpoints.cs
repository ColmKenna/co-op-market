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
        BuyingGroupEndpoints.Map(app);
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
        seller.MapGet("/group-requests", BulkPurchaseRequests.ListForSellerAsync);
        seller.MapPut("/group-requests/{requestId:guid}/offer", BulkPurchaseRequests.SubmitOfferAsync);
        seller.MapPost("/group-requests/{requestId:guid}/decline", BulkPurchaseRequests.DeclineRequestAsync);
        seller.MapPost("/group-requests/{requestId:guid}/shortfall-decision", BulkPurchaseRequests.SellerShortfallDecisionAsync);
        seller.MapGet("/group-orders", GroupOrderFulfilment.ListForSellerAsync);
        seller.MapPut("/group-orders/{orderId:guid}/status", GroupOrderFulfilment.UpdateStatusAsync);
        DeliveryEndpoints.Map(seller);
    }

    private static async Task<IResult> ListAsync(
        Guid? business, Guid? edit, int? page, bool? low, HttpContext context, SellerCatalogues catalogues,
        CatalogueDbContext db, CategoryTreeCache tree, CancellationToken token)
    {
        if (await catalogues.FindAsync(context, business, token) is not { } catalogue)
            return Results.Forbid();

        CommerceRole role = catalogue.SellerRole;
        Guid? businessId = catalogue.Business?.Id;
        const int pageSize = 25;
        var query = db.Products.AsNoTracking().Where(p => p.BusinessId == businessId && p.SellerRole == role);
        if (edit.HasValue)
            query = query.Where(p => p.Id == edit);
        else if (low == true)
            query = query.Where(p => p.State == ProductState.Active && p.Available - p.Reserved <= p.LowStockThreshold);

        var sorted = query.OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Sku);
        // Keep the original full representation for API clients that did not request a list page.
        bool summary = page.HasValue && !edit.HasValue;
        int offset = (Math.Clamp(page ?? 1, 1, 1_000_000) - 1) * pageSize;
        object[] products = summary
            ? await sorted.Skip(offset).Take(pageSize + 1).Select(p => new
            {
                p.Id, p.Name, p.Sku, p.Unit, p.MinimumOrderQuantity, p.CategoryId, p.PublishOnCompletion,
                State = p.State.ToString(), Sellable = p.Available - p.Reserved,
                StockStatus = p.Available == p.Reserved ? "Out of stock" :
                    p.Available - p.Reserved <= p.LowStockThreshold ? "Low stock" : "In stock",
                ImageIds = p.Images.OrderBy(i => i.Position).Take(1).Select(i => i.Id).ToArray()
            }).ToArrayAsync(token)
            : await sorted.Select(p => new
            {
                p.Id, p.Name, p.Sku, p.Description, p.Brand, p.Tags, p.Highlights, p.Specifications, p.Version, p.Sellable, p.StockStatus,
                ImageIds = p.Images.OrderBy(i => i.Position).Select(i => i.Id).ToArray(), p.Unit, p.MinimumOrderQuantity, p.IsFinalSale, p.CategoryId,
                State = p.State.ToString(), p.PublishOnCompletion
            }).ToArrayAsync(token);

        var categories = await tree.GetAsync(db, null, token);
        return Results.Ok(new
        {
            complete = catalogue.Business?.IsComplete ?? false,
            represents = catalogue.IsOwner ? null : catalogue.Business?.Name,
            products = summary ? products.Take(pageSize) : products,
            hasMore = summary && products.Length > pageSize,
            categories = categories.Values.Select(c => new { c.Id, Path = BuyerCatalogue.PathOf(c, categories) }).OrderBy(c => c.Path)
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
