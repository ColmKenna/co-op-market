using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal static class RestockEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/products/{id:guid}/restock", SubscribeAsync);
        group.MapDelete("/products/{id:guid}/restock", CancelAsync);
        group.MapGet("/me/restock", ListAsync);
    }

    private static async Task<IResult> SubscribeAsync(Guid id, HttpContext context, IMemberDirectory members,
        CatalogueDbContext db, BuyerSellers sellers, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        var item = await BuyerCatalogue.Published(db).Where(p => p.Id == id)
            .Select(p => new { p.BusinessId, p.SellerRole, p.Available, p.Reserved }).SingleOrDefaultAsync(token);
        if (item is null || !(await sellers.FindAsync([item.BusinessId], member.Id, token)).Any(s => s.Role == item.SellerRole))
            return Results.NotFound();
        if (item.Available > item.Reserved)
            return Results.Conflict();

        db.RestockRequests.Add(new RestockRequest
        {
            Id = Guid.NewGuid(), MemberId = member.Id, ProductId = id, RequestedAtUtc = clock.GetUtcNow()
        });
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            // Retried PUT or a second tab. The first request will notify the member.
        }
        return Results.NoContent();
    }

    private static async Task<IResult> CancelAsync(Guid id, HttpContext context, IMemberDirectory members,
        CatalogueDbContext db, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        await db.RestockRequests.Where(r => r.ProductId == id && r.MemberId == member.Id).ExecuteDeleteAsync(token);
        return Results.NoContent();
    }

    private static async Task<IResult> ListAsync(HttpContext context, IMemberDirectory members,
        CatalogueDbContext db, BuyerSellers sellers, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        var mine = await db.RestockRequests.Where(r => r.MemberId == member.Id)
            .OrderByDescending(r => r.RequestedAtUtc)
            .Select(r => new { r.ProductId, r.RequestedAtUtc, r.Product.Name, r.Product.State,
                r.Product.BusinessId, r.Product.SellerRole }).ToArrayAsync(token);
        var visible = (await sellers.FindAsync(mine.Select(r => r.BusinessId).Distinct().ToArray(), member.Id, token))
            .Select(b => (b.Id, b.Role)).ToHashSet();
        return Results.Ok(mine.Select(r => new
        {
            r.ProductId, r.RequestedAtUtc,
            Name = r.State == ProductState.Active && visible.Contains((r.BusinessId, r.SellerRole)) ? r.Name : null
        }));
    }
}
