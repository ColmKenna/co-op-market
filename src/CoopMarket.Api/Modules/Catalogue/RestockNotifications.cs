using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed class RestockNotifications(CatalogueDbContext db, ICommerceDirectory commerce,
    IBuyerAccounts accounts, TimeProvider clock, ILogger<RestockNotifications> logger)
{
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
