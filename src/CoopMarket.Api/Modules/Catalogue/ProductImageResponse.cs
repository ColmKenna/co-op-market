using CoopMarket.Api.Modules.Catalogue.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace CoopMarket.Api.Modules.Catalogue;

/// <summary>Called only after checking visibility. An upload always creates a new image ID.</summary>
internal static class ProductImageResponse
{
    internal static async Task<IResult> ReadAsync(
        CatalogueDbContext db, HttpContext context, Guid productId, Guid imageId, CancellationToken token)
    {
        var images = db.ProductImages.AsNoTracking().Where(i => i.ProductId == productId && i.Id == imageId);
        var tag = new EntityTagHeaderValue($"\"{imageId:N}\"");
        bool matches = context.Request.GetTypedHeaders().IfNoneMatch?.Any(
            value => value == EntityTagHeaderValue.Any || value.Compare(tag, useStrongComparison: false)) == true;
        byte[]? content = null;
        if (matches)
        {
            if (!await images.AnyAsync(token))
                return Results.NotFound();
        }
        else
        {
            content = await images.Select(i => i.Content).SingleOrDefaultAsync(token);
            if (content is null)
                return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "private, max-age=86400";
        context.Response.Headers.ETag = tag.ToString();
        return matches ? Results.StatusCode(StatusCodes.Status304NotModified) : Results.Bytes(content!, "image/jpeg");
    }
}
