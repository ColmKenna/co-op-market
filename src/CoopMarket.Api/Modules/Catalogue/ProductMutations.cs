using System.Diagnostics;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal enum ProductSaveStatus { Ok, Forbid, Conflict, ValidationError }

internal sealed record ProductSaveResult(
    ProductSaveStatus Status, Guid? Id = null, Dictionary<string, string[]>? Errors = null)
{
    public static ProductSaveResult Ok(Guid id) => new(ProductSaveStatus.Ok, Id: id);
    public static ProductSaveResult Forbid() => new(ProductSaveStatus.Forbid);
    public static ProductSaveResult Conflict() => new(ProductSaveStatus.Conflict);
    public static ProductSaveResult ValidationError(Dictionary<string, string[]> errors) =>
        new(ProductSaveStatus.ValidationError, Errors: errors);
}

internal sealed class ProductMutations(
    SellerCatalogues catalogues,
    ProductChanges changes,
    ICommerceDirectory commerce,
    CatalogueDbContext db,
    CategoryTreeCache categories,
    TimeProvider clock)
{
    private const int MaxSaveAttempts = 3;

    public Task<ProductSaveResult> CreateAsync(
        Guid? businessId, DraftRequest input, HttpContext context, CancellationToken token) =>
        SaveAsync(null, businessId, input, context, token);

    public async Task<ProductSaveResult> EditAsync(
        Guid id, DraftRequest input, HttpContext context, CancellationToken token)
    {
        if (await db.Products.Where(p => p.Id == id).Select(p => (Guid?)p.BusinessId).SingleOrDefaultAsync(token) is not { } businessId)
            return ProductSaveResult.Forbid();
        return await SaveAsync(id, businessId, input, context, token);
    }

    private async Task<ProductSaveResult> SaveAsync(
        Guid? productId, Guid? businessId, DraftRequest input, HttpContext context, CancellationToken token)
    {
        if (await catalogues.FindAsync(context, businessId, token) is not { } catalogue)
            return ProductSaveResult.Forbid();

        Dictionary<string, string[]> errors = await ValidateAsync(input, token);
        if (errors.Count != 0)
            return ProductSaveResult.ValidationError(errors);

        SellerBusiness business = catalogue.Business ?? await commerce.EnsureBusinessAsync(catalogue.MemberId, token);
        string sku = input.Sku!.Trim();
        string? newCategoryName = input.NewCategory?.Trim();

        for (int attempt = 0; attempt < MaxSaveAttempts; attempt++)
        {
            (Product? product, ProductSaveResult? resolutionError) = await ResolveProductAsync(
                productId, input, sku, business.Id, catalogue.SellerRole, token);
            if (resolutionError is not null)
                return resolutionError;

            if (await db.Products.AnyAsync(p => p.BusinessId == business.Id && p.Sku == sku && p.Id != product!.Id, token))
                return ProductSaveResult.ValidationError(new Dictionary<string, string[]> { ["sku"] = ["This SKU is already in your business catalogue."] });

            Guid categoryId = await ResolveCategoryIdAsync(input.CategoryId, newCategoryName, token);
            ApplyProductFields(product!, input, sku, categoryId, business.IsComplete);
            changes.Record(product!, catalogue.MemberId, productId is null ? ProductChangeKind.Created : ProductChangeKind.DetailsChanged);

            if (await CommitAttemptAsync(product!.Id, attempt, token) is { } committed)
                return committed;
        }

        throw new UnreachableException();
    }

    private async Task<Dictionary<string, string[]>> ValidateAsync(DraftRequest input, CancellationToken token)
    {
        Dictionary<string, string[]> errors = input.Validate();
        if (input.CategoryId is { } id && !await db.Categories.AnyAsync(c => c.Id == id, token))
            errors["categoryId"] = ["Choose an existing category."];
        return errors;
    }

    private async Task<(Product? Product, ProductSaveResult? Error)> ResolveProductAsync(
        Guid? productId, DraftRequest input, string sku, Guid businessId, CommerceRole role, CancellationToken token)
    {
        if (productId is { } existingId)
        {
            if (await db.Products.SingleOrDefaultAsync(p => p.Id == existingId &&
                    p.BusinessId == businessId && p.SellerRole == role, token) is not { } found)
                return (null, ProductSaveResult.Forbid());
            if (!ProductChanges.MatchesVersion(found, input.Version))
                return (null, ProductSaveResult.Conflict());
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

    private async Task<Guid> ResolveCategoryIdAsync(Guid? parentCategoryId, string? newCategoryName, CancellationToken token)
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

    private async Task<ProductSaveResult?> CommitAttemptAsync(Guid productId, int attempt, CancellationToken token)
    {
        try
        {
            bool createdCategory = db.ChangeTracker.Entries<Category>().Any(c => c.State == EntityState.Added);
            await db.SaveChangesAsync(token);
            if (createdCategory)
                categories.Invalidate();
            return ProductSaveResult.Ok(productId);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ProductSaveResult.Conflict();
        }
        catch (DbUpdateException error) when (attempt < MaxSaveAttempts - 1 && SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            // A concurrent save may have claimed this SKU or created the same category.
            db.ChangeTracker.Clear();
            return null;
        }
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
