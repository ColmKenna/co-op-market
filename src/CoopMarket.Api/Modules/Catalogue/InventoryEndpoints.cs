using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record StockInput(string Version, int? Available, int? LowStockThreshold, bool AutoHide)
{
    internal Dictionary<string, string[]> Validate(Product product)
    {
        Dictionary<string, string[]> errors = [];
        if (Available is null or < 0)
            errors["available"] = ["Enter a whole number of zero or more."];
        else if (Available < product.Reserved)
            errors["reserved"] = [$"{product.Reserved} units are reserved. Enter at least {product.Reserved}."];
        if (LowStockThreshold is null or < 1)
            errors["lowStockThreshold"] = ["Low-stock threshold must be at least 1"];
        return errors;
    }

    internal bool Apply(Product product, DateTimeOffset now)
    {
        int before = product.Sellable;
        int previousThreshold = product.LowStockThreshold;
        product.Available = Available!.Value;
        product.LowStockThreshold = LowStockThreshold!.Value;
        product.AutoHide = AutoHide;
        product.StockUpdatedAtUtc = now;
        return before > previousThreshold && product.Sellable < before && product.Sellable <= product.LowStockThreshold;
    }
}

internal static class InventoryEndpoints
{
    internal static void Map(RouteGroupBuilder seller)
    {
        seller.MapGet("/products/{id:guid}/inventory", GetAsync);
        seller.MapPut("/products/{id:guid}/inventory", UpdateAsync);
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext context, ProductChanges changes, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned)
            return Results.Forbid();
        Product p = owned.Product;
        return Results.Ok(new
        {
            p.Name, p.Sku, p.Unit, p.Version, p.StockStatus, p.Available, p.Reserved, p.Incoming, p.Sellable,
            p.LowStockThreshold, p.AutoHide, p.StockUpdatedAtUtc
        });
    }

    private static async Task<IResult> UpdateAsync(Guid id, StockInput input, HttpContext context,
        ProductChanges changes, IMemberDirectory members, CatalogueDbContext db, AlertSender<CatalogueDbContext> alerts,
        RestockNotifications restock, TimeProvider clock, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned ||
            await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();

        Product product = owned.Product;
        var errors = input.Validate(product);
        if (errors.Count != 0)
            return Results.ValidationProblem(errors);
        if (input.Version != Convert.ToBase64String(product.Version))
            return Results.Conflict();

        DateTimeOffset now = clock.GetUtcNow();
        bool wasEmpty = product.Sellable == 0;
        bool crossed = input.Apply(product, now);
        if (crossed)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = member.Id, Kind = AlertKind.LowStock, SubjectId = product.Id,
                Title = $"{product.Name} · {product.Sellable} units left", CreatedAtUtc = now
            });
        }
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
        bool availableAgain = wasEmpty && product.Sellable > 0 && product.State == ProductState.Active;
        if (availableAgain)
            await restock.QueueReadyAsync(id, token);
        if (crossed || availableAgain)
            await alerts.DeliverAsync(token);
        return Results.NoContent();
    }
}
