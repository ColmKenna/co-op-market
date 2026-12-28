using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record ProductAction(string? Version, string? Action, Guid? ImageId = null, bool Confirm = false);

/// <param name="MemberId">Who works on it now.</param>
/// <param name="IsOwner">Otherwise they are a salesperson of the wholesaler.</param>
internal sealed record ManagedProduct(Product Product, SellerBusiness Business, Guid MemberId, bool IsOwner)
{
    /// <summary>For the website, so that a salesperson gets back to the right catalogue.</summary>
    public Guid? RepresentedBusinessId => IsOwner ? null : Business.Id;
}

internal sealed class ProductChanges(CatalogueDbContext db, SellerCatalogues catalogues, TimeProvider clock)
{
    private const int ListLimit = 20;

    internal static void Map(RouteGroupBuilder seller)
    {
        seller.MapGet("/products/{id:guid}/changes", ListAsync);
        seller.MapGet("/products/{id:guid}/images/{imageId:guid}", GetImageAsync);
        seller.MapPost("/products/{id:guid}/actions", ChangeAsync);
        seller.MapPost("/products/{id:guid}/images", UploadAsync)
            .WithMetadata(new RequestSizeLimitAttribute(101 * 1024 * 1024))
            .DisableAntiforgery(); // Bearer token endpoint. The web form validates its antiforgery token.
    }

    internal static bool MatchesVersion(Product product, string? version) =>
        string.Equals(Convert.ToBase64String(product.Version), version, StringComparison.Ordinal);

    /// <returns>Null when the member may not manage this product.</returns>
    internal async Task<ManagedProduct?> FindAsync(HttpContext context, Guid id, CancellationToken token) =>
        await db.Products.SingleOrDefaultAsync(p => p.Id == id, token) is { } product &&
        await catalogues.FindAsync(context, product.BusinessId, token) is { Business: { } business } catalogue &&
        catalogue.SellerRole == product.SellerRole
            ? new ManagedProduct(product, business, catalogue.MemberId, catalogue.IsOwner)
            : null;

    /// <summary>Notes who did this. The caller saves it together with the change itself.</summary>
    internal void Record(Product product, Guid memberId, ProductChangeKind kind) => db.ProductChanges.Add(new ProductChange
    {
        Id = Guid.NewGuid(), ProductId = product.Id, MemberId = memberId, Kind = kind, AtUtc = clock.GetUtcNow()
    });

    /// <summary>The latest changes, and who made them.</summary>
    private static async Task<IResult> ListAsync(Guid id, HttpContext context, ProductChanges changes,
        IMemberDirectory members, ICommerceDirectory commerce, CatalogueDbContext db, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } managed)
            return Results.Forbid();
        var latest = await db.ProductChanges.AsNoTracking().Where(change => change.ProductId == id)
            .OrderByDescending(change => change.AtUtc).ThenBy(change => change.Id).Take(ListLimit)
            .Select(change => new { change.Kind, change.MemberId, change.AtUtc }).ToArrayAsync(token);
        // A long history must not push out who made the product.
        if (latest.Length == ListLimit && latest.All(change => change.Kind != ProductChangeKind.Created))
            latest =
            [
                .. latest[..^1], .. await db.ProductChanges.AsNoTracking()
                    .Where(change => change.ProductId == id && change.Kind == ProductChangeKind.Created)
                    .Select(change => new { change.Kind, change.MemberId, change.AtUtc }).ToArrayAsync(token)
            ];
        Dictionary<Guid, string> names = await members.FindNamesAsync(
            [.. latest.Select(change => change.MemberId).OfType<Guid>().Distinct()], token);
        // Salespeople know the business, not which member owns it.
        if (!managed.IsOwner &&
            (await commerce.FindOwnersAsync([managed.Business.Id], token)).TryGetValue(managed.Business.Id, out Guid owner))
            names[owner] = managed.Business.Name;
        return Results.Ok(latest.Select(change => new
        {
            Kind = change.Kind.ToString(), change.AtUtc, By = change.MemberId is { } by ? names.GetValueOrDefault(by) : null
        }));
    }

    private static async Task<IResult> GetImageAsync(
        Guid id, Guid imageId, HttpContext context, SellerCatalogues sellers, CatalogueDbContext db, CancellationToken token)
    {
        // A salesperson must supply the represented business, which is determined by the product.
        Guid? represented = null;
        if (context.GetActiveCommerceRole() == CommerceRole.Salesperson)
            represented = await db.Products.AsNoTracking().Where(p => p.Id == id)
                .Select(p => (Guid?)p.BusinessId).SingleOrDefaultAsync(token);
        if (await sellers.FindAsync(context, represented, token) is not { Business: { } business } seller ||
            !await db.Products.AsNoTracking().AnyAsync(p =>
                p.Id == id && p.BusinessId == business.Id && p.SellerRole == seller.SellerRole, token))
            return Results.Forbid();
        return await ProductImageResponse.ReadAsync(db, context, id, imageId, token);
    }

    private static async Task<IResult> UploadAsync(
        Guid id, [FromForm] string version, IFormFileCollection photos, HttpContext context, ProductChanges changes,
        CatalogueDbContext db, PhotoCleaner cleaner, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned)
            return Results.Forbid();
        if (!MatchesVersion(owned.Product, version))
            return Results.Conflict();

        int count = await db.ProductImages.CountAsync(i => i.ProductId == id, token);
        if (photos.Count == 0 || count + photos.Count > ProductImage.Limit)
            return Error("Choose images to upload. A product can have up to 10 images.");
        if (photos.Any(f => f.Length > PhotoCleaner.MaxUploadBytes))
            return Error("Each image must be 10 MB or smaller.");
        if (await cleaner.CleanAsync(photos, token) is not { } images)
            return Error(PhotoCleaner.NotAPhoto);
        foreach (byte[] bytes in images)
            db.ProductImages.Add(new ProductImage { Id = Guid.NewGuid(), ProductId = id, Content = bytes, Position = count++ });
        return await changes.SaveAsync(owned, ProductChangeKind.ImagesChanged, token);
    }

    private static async Task<IResult> ChangeAsync(
        Guid id, ProductAction input, HttpContext context, ProductChanges changes,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned)
            return Results.Forbid();
        Product product = owned.Product;
        if (!MatchesVersion(product, input.Version))
            return Results.Conflict();

        (IResult? earlyResult, ProductChangeKind? kind) = input.Action switch
        {
            "publish" => (await PublishAsync(product, owned.Business, db, clock, token), ProductChangeKind.Published),
            "draft" => (ApplyStateChange(product, input.Action), ProductChangeKind.ReturnedToDraft),
            "pause" => (ApplyStateChange(product, input.Action), ProductChangeKind.Paused),
            "delete" => (ApplyDelete(owned, input.Confirm, db), (ProductChangeKind?)null),
            "earlier" or "later" or "remove" => (await ChangeImagesAsync(product, input, db, token), ProductChangeKind.ImagesChanged),
            _ => (Error("Choose a product action."), (ProductChangeKind?)null)
        };
        return earlyResult ?? await changes.SaveAsync(owned, kind, token);
    }

    private static async Task<IResult?> PublishAsync(
        Product product, SellerBusiness business, CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (!business.IsComplete)
            return Error("Complete your business profile before publishing.");
        if (!await db.ProductImages.AnyAsync(i => i.ProductId == product.Id, token))
            return Error("At least one product image is required to publish.");
        if (product.UnitPrice is null)
            return Error("Set a unit price before publishing.");
        if (product.State == ProductState.Active)
            return Results.NoContent();
        product.State = ProductState.Active;
        product.PublishedAtUtc = clock.GetUtcNow();
        product.PublishOnCompletion = false;
        return null;
    }

    private static IResult? ApplyStateChange(Product product, string action)
    {
        if (action == "pause" && product.State != ProductState.Active)
            return Error("Only an active product can be paused.");
        product.State = action == "draft" ? ProductState.Draft : ProductState.Paused;
        product.PublishOnCompletion = false;
        return null;
    }

    private static IResult? ApplyDelete(ManagedProduct owned, bool confirm, CatalogueDbContext db)
    {
        if (!owned.IsOwner)
            return Results.Forbid();
        if (!confirm)
            return Error("Confirm permanent deletion first.");
        db.Products.Remove(owned.Product);
        return null;
    }

    private static async Task<IResult?> ChangeImagesAsync(
        Product product, ProductAction input, CatalogueDbContext db, CancellationToken token)
    {
        // Select IDs only. Reordering should never read the image bytes.
        List<Guid> ids = await db.ProductImages.Where(i => i.ProductId == product.Id)
            .OrderBy(i => i.Position).Select(i => i.Id).ToListAsync(token);
        if (input.ImageId is not { } imageId || !ids.Contains(imageId))
            return Error("Choose an image on this product.");

        int index = ids.IndexOf(imageId);
        ids.RemoveAt(index);
        if (input.Action == "remove")
        {
            db.ProductImages.Remove(new ProductImage { Id = imageId, ProductId = product.Id, Content = [] });
            if (ids.Count == 0 && product.State == ProductState.Active)
                product.State = ProductState.Draft;
        }
        else
        {
            int target = index + (input.Action == "earlier" ? -1 : 1);
            if (target < 0 || target > ids.Count)
                return Error("The image is already at that end.");
            ids.Insert(target, imageId);
        }

        for (int position = 0; position < ids.Count; position++)
        {
            var image = new ProductImage { Id = ids[position], ProductId = product.Id, Position = position, Content = [] };
            db.Attach(image).Property(i => i.Position).IsModified = true;
        }
        return null;
    }

    private static IResult Error(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["product"] = [message] });

    /// <param name="kind">Null when nobody will be able to read what changed, because the product is deleted.</param>
    internal async Task<IResult> SaveAsync(ManagedProduct managed, ProductChangeKind? kind, CancellationToken token)
    {
        Product product = managed.Product;
        if (kind is { } change)
            Record(product, managed.MemberId, change);
        // Use the product rowversion for all image changes, including two concurrent attempts to add image ten.
        if (db.Entry(product).State != EntityState.Deleted)
            db.Entry(product).Property(p => p.State).IsModified = true;
        try
        {
            await db.SaveChangesAsync(token);
            return Results.NoContent();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
    }
}
