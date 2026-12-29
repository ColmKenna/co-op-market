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

    private sealed record ReadyRestockRow(RestockRequest Request, string Name, Guid BusinessId, CommerceRole SellerRole);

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

        // Resolve seller visibility for at most one batch at a time. Hidden sellers retain
        // their subscriptions, so keep looking if a whole batch belongs to hidden sellers.
        var ordered = ready.AsNoTracking().OrderBy(r => r.RequestedAtUtc).ThenBy(r => r.Id);
        for (int offset = 0; ; offset += BatchSize)
        {
            var page = offset == 0 ? ordered : ordered.Skip(offset);
            var rows = await page.Take(BatchSize)
                .Select(r => new ReadyRestockRow(r, r.Product.Name, r.Product.BusinessId, r.Product.SellerRole))
                .ToArrayAsync(token);
            if (rows.Length == 0)
                return [];

            var sellers = await commerce.VisibleSellersAsync([.. rows.Select(row => row.BusinessId).Distinct()], token);
            var visible = sellers.Select(s => (s.Id, s.Role)).ToHashSet();
            var batch = rows.Where(row => visible.Contains((row.BusinessId, row.SellerRole))).ToArray();
            if (batch.Length > 0 || rows.Length < BatchSize || productId.HasValue)
                return batch;
        }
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
