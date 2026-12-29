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
    private const int BatchSize = 200;

    private sealed record ReadyRestockRow(RestockRequest Request, string Name, Guid BusinessId);

    // Run after a stock increase and on the minute job so a pause, concurrent subscription or
    // interrupted response cannot leave an available product waiting indefinitely.
    internal async Task QueueReadyAsync(Guid? productId, CancellationToken token)
    {
        try
        {
            ReadyRestockRow[] batch = await LoadReadyBatchAsync(productId, token);
            if (batch.Length == 0)
                return;

            await StageBatchAsync(batch, token);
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

    private async Task<ReadyRestockRow[]> LoadReadyBatchAsync(Guid? productId, CancellationToken token)
    {
        IQueryable<RestockRequest> ready = db.RestockRequests.Where(r => r.Product.State == ProductState.Active &&
            r.Product.Available > r.Product.Reserved && r.Product.UnitPrice != null && r.Product.Images.Any());
        if (productId is { } id)
            ready = ready.Where(r => r.ProductId == id);

        Guid[] ids = await ready.Select(r => r.Product.BusinessId).Distinct().ToArrayAsync(token);
        if (ids.Length == 0)
            return [];

        List<VisibleSeller> visible = await commerce.VisibleSellersAsync(ids, token);
        Guid[] wholesale = [.. visible.Where(s => s.Role == CommerceRole.Wholesaler).Select(s => s.Id)];
        Guid[] retail = [.. visible.Where(s => s.Role == CommerceRole.Retailer).Select(s => s.Id)];
        return await ready.Where(r =>
                (r.Product.SellerRole == CommerceRole.Wholesaler && wholesale.Contains(r.Product.BusinessId)) ||
                (r.Product.SellerRole == CommerceRole.Retailer && retail.Contains(r.Product.BusinessId)))
            .OrderBy(r => r.RequestedAtUtc).ThenBy(r => r.Id).Take(BatchSize)
            .Select(r => new ReadyRestockRow(r, r.Product.Name, r.Product.BusinessId)).ToArrayAsync(token);
    }

    private async Task StageBatchAsync(ReadyRestockRow[] batch, CancellationToken token)
    {
        HashSet<(Guid BusinessId, Guid BuyerId)> blocked = await accounts.FindBlockedAsync(
            [.. batch.Select(r => r.BusinessId).Distinct()],
            [.. batch.Select(r => r.Request.MemberId).Distinct()],
            token);
        DateTimeOffset now = clock.GetUtcNow();

        foreach (ReadyRestockRow row in batch)
        {
            RestockRequest request = row.Request;
            db.RestockRequests.Remove(request);
            // The product is hidden from a buyer whom the seller blocked, so the request ends without a word.
            if (blocked.Contains((row.BusinessId, request.MemberId)))
                continue;

            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                AlertId = request.Id,
                MemberId = request.MemberId,
                Kind = AlertKind.BackInStock,
                SubjectId = request.ProductId,
                Title = row.Name,
                CreatedAtUtc = now
            });
        }
    }
}
