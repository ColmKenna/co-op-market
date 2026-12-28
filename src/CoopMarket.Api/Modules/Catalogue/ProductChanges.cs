using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record ProductAction(string? Version, string? Action, Guid? ImageId = null, bool Confirm = false);

internal sealed class ProductChanges(CatalogueDbContext db, IMemberDirectory members, ICommerceDirectory commerce)
{
    internal static void Map(RouteGroupBuilder seller)
    {
        seller.MapGet("/products/{id:guid}/images/{imageId:guid}", GetImageAsync);
        seller.MapPost("/products/{id:guid}/actions", ChangeAsync);
        seller.MapPost("/products/{id:guid}/images", UploadAsync)
            .WithMetadata(new RequestSizeLimitAttribute(101 * 1024 * 1024))
            .DisableAntiforgery(); // Bearer token endpoint. The web form validates its antiforgery token.
    }

    internal static bool MatchesVersion(Product product, string? version) =>
        string.Equals(Convert.ToBase64String(product.Version), version, StringComparison.Ordinal);

    internal async Task<(Product Product, SellerBusiness Business, Guid MemberId)?> FindAsync(
        HttpContext context, Guid id, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member ||
            context.GetActiveCommerceRole() is not { } role ||
            await commerce.FindBusinessAsync(member.Id, token) is not { IsHidden: false } business)
            return null;
        Product? product = await db.Products.SingleOrDefaultAsync(
            p => p.Id == id && p.BusinessId == business.Id && p.SellerRole == role, token);
        return product is null ? null : (product, business, member.Id);
    }

    private static async Task<IResult> GetImageAsync(
        Guid id, Guid imageId, HttpContext context, ProductChanges changes, CatalogueDbContext db, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is null)
            return Results.Forbid();
        byte[]? content = await db.ProductImages.Where(i => i.Id == imageId && i.ProductId == id)
            .Select(i => i.Content).SingleOrDefaultAsync(token);
        context.Response.Headers.CacheControl = "private, no-store";
        return content is null ? Results.NotFound() : Results.Bytes(content, "image/jpeg");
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
        return await changes.SaveAsync(owned.Product, token);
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

        IResult? earlyResult = input.Action switch
        {
            "publish" => await PublishAsync(product, owned.Business, db, clock, token),
            "draft" or "pause" => ApplyStateChange(product, input.Action),
            "delete" => ApplyDelete(product, input.Confirm, db),
            "earlier" or "later" or "remove" => await ChangeImagesAsync(product, input, db, token),
            _ => Error("Choose a product action.")
        };
        return earlyResult ?? await changes.SaveAsync(product, token);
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

    private static IResult? ApplyDelete(Product product, bool confirm, CatalogueDbContext db)
    {
        if (!confirm)
            return Error("Confirm permanent deletion first.");
        db.Products.Remove(product);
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

    internal async Task<IResult> SaveAsync(Product product, CancellationToken token)
    {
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
