using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed class RestockNotifications(CatalogueDbContext db, ICommerceDirectory commerce,
    IBuyerAccounts accounts, TimeProvider clock, ILogger<RestockNotifications> logger)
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

    // Run after a stock increase and on the minute job so a pause, concurrent subscription or
    // interrupted response cannot leave an available product waiting indefinitely.
    internal async Task QueueReadyAsync(Guid? productId, CancellationToken token)
    {
        try
        {
            var ready = db.RestockRequests.Where(r => r.Product.State == ProductState.Active &&
                r.Product.Available > r.Product.Reserved && r.Product.UnitPrice != null && r.Product.Images.Any());
            if (productId is { } id)
                ready = ready.Where(r => r.ProductId == id);
            var ids = await ready.Select(r => r.Product.BusinessId).Distinct().ToArrayAsync(token);
            if (ids.Length == 0)
                return;
            var visible = await commerce.VisibleSellersAsync(ids, token);
            var wholesale = visible.Where(s => s.Role == CommerceRole.Wholesaler).Select(s => s.Id).ToArray();
            var retail = visible.Where(s => s.Role == CommerceRole.Retailer).Select(s => s.Id).ToArray();
            var batch = await ready.Where(r =>
                    (r.Product.SellerRole == CommerceRole.Wholesaler && wholesale.Contains(r.Product.BusinessId)) ||
                    (r.Product.SellerRole == CommerceRole.Retailer && retail.Contains(r.Product.BusinessId)))
                .OrderBy(r => r.RequestedAtUtc).ThenBy(r => r.Id).Take(200)
                .Select(r => new { Request = r, r.Product.Name, r.Product.BusinessId }).ToArrayAsync(token);
            var blocked = await accounts.FindBlockedAsync(batch.Select(r => r.BusinessId).Distinct().ToArray(),
                batch.Select(r => r.Request.MemberId).Distinct().ToArray(), token);

            foreach (var row in batch)
            {
                var request = row.Request;
                db.RestockRequests.Remove(request);
                // The product is hidden from a buyer whom the seller blocked, so the request ends without a word.
                if (blocked.Contains((row.BusinessId, request.MemberId)))
                    continue;
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    AlertId = request.Id, MemberId = request.MemberId, Kind = AlertKind.BackInStock,
                    SubjectId = request.ProductId, Title = row.Name, CreatedAtUtc = clock.GetUtcNow()
                });
            }
            // Deleting the request and writing its durable alert commit together. A concurrent
            // cancellation or second worker causes the whole batch to roll back.
            await db.SaveChangesAsync(token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(error, "Restock notifications will be checked again next minute");
        }
    }
}
