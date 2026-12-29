using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal enum InventoryUpdateStatus { NoContent, Forbid, Conflict, ValidationError }

internal sealed record InventoryUpdateResult(InventoryUpdateStatus Status, Dictionary<string, string[]>? Errors = null)
{
    public static InventoryUpdateResult NoContent() => new(InventoryUpdateStatus.NoContent);
    public static InventoryUpdateResult Forbid() => new(InventoryUpdateStatus.Forbid);
    public static InventoryUpdateResult Conflict() => new(InventoryUpdateStatus.Conflict);
    public static InventoryUpdateResult ValidationError(Dictionary<string, string[]> errors) =>
        new(InventoryUpdateStatus.ValidationError, errors);
}

internal sealed class InventoryMutations(
    ProductChanges changes,
    ICommerceDirectory commerce,
    CatalogueDbContext db,
    AlertSender<CatalogueDbContext> alerts,
    RestockNotifications restock,
    TimeProvider clock)
{
    public async Task<InventoryUpdateResult> UpdateAsync(
        Guid id, StockInput input, HttpContext context, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned)
            return InventoryUpdateResult.Forbid();

        Product product = owned.Product;
        Dictionary<string, string[]> errors = input.Validate(product);
        if (errors.Count != 0)
            return InventoryUpdateResult.ValidationError(errors);
        if (!ProductChanges.MatchesVersion(product, input.Version))
            return InventoryUpdateResult.Conflict();

        bool wasEmpty = product.Sellable == 0;
        bool crossed = await ApplyStockChangeAsync(owned, input, token);
        if (!await TrySaveAsync(token))
            return InventoryUpdateResult.Conflict();

        await NotifyAfterSaveAsync(id, product, wasEmpty, crossed, token);
        return InventoryUpdateResult.NoContent();
    }

    private async Task<bool> ApplyStockChangeAsync(ManagedProduct owned, StockInput input, CancellationToken token)
    {
        Product product = owned.Product;
        DateTimeOffset now = clock.GetUtcNow();
        bool crossed = input.Apply(product, now);
        if (crossed && (await commerce.FindOwnersAsync([product.BusinessId], token)).TryGetValue(product.BusinessId, out Guid owner))
            db.OutgoingAlerts.Add(CatalogueData.LowStock(product, owner, now));
        changes.Record(product, owned.MemberId, ProductChangeKind.StockChanged);
        return crossed;
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        try
        {
            await db.SaveChangesAsync(token);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private async Task NotifyAfterSaveAsync(
        Guid productId, Product product, bool wasEmpty, bool crossed, CancellationToken token)
    {
        bool availableAgain = wasEmpty && product.Sellable > 0 && product.State == ProductState.Active;
        if (availableAgain)
            await restock.QueueReadyAsync(productId, token);
        if (crossed || availableAgain)
            await alerts.DeliverAsync(token);
    }
}
