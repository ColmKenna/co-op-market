using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal static class PriceEndpoints
{
    internal static void Map(RouteGroupBuilder seller)
    {
        seller.MapGet("/products/{id:guid}/prices", GetAsync);
        seller.MapPut("/products/{id:guid}/prices", SaveAsync);
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext context, ProductChanges changes,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned)
            return Results.Forbid();
        Product product = owned.Product;
        await db.Entry(product).Collection(p => p.Tiers).LoadAsync(token);
        bool noVat = owned.Business.IsNotVatRegistered;
        DateOnly today = Ireland.Today(clock);
        return Results.Ok(new
        {
            owned.RepresentedBusinessId, product.Name, product.Version, product.SellerRole, product.MinimumOrderQuantity, product.UnitPrice,
            noVat, VatRate = noVat ? 0 : product.VatRate, product.SalePrice, product.SaleFrom, product.SaleUntil,
            Tiers = product.Tiers.OrderBy(t => t.Role).ThenBy(t => t.Quantity)
                .Select(t => new TierInput(t.Role, t.Quantity, t.Price)),
            Preview = product.UnitPrice is null ? null : Enum.GetValues<CommerceRole>().Select(role => new
            {
                Role = role, Price = ProductPricing.Quote(product, role, product.MinimumOrderQuantity, noVat, today)
            })
        });
    }

    private static async Task<IResult> SaveAsync(Guid id, PriceInput input, HttpContext context,
        ProductChanges changes, CatalogueDbContext db, CancellationToken token)
    {
        if (await changes.FindAsync(context, id, token) is not { } owned)
            return Results.Forbid();
        Product product = owned.Product;
        if (input.Version != Convert.ToBase64String(product.Version))
            return Results.Conflict();
        if (input.Error(product.SellerRole, owned.Business.IsNotVatRegistered) is { } error)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["prices"] = [error] });

        product.UnitPrice = input.UnitPrice;
        product.VatRate = input.VatRate;
        product.SalePrice = input.SalePrice;
        product.SaleFrom = input.SaleFrom;
        product.SaleUntil = input.SaleUntil;

        await db.Entry(product).Collection(p => p.Tiers).LoadAsync(token);
        var remaining = product.Tiers.ToDictionary(t => (t.Role, t.Quantity));
        foreach (var row in input.Tiers ?? [])
        {
            if (remaining.Remove((row.Role, row.Quantity), out var tier))
                tier.Price = row.Price;
            else
                product.Tiers.Add(new PriceTier { Role = row.Role, Quantity = row.Quantity, Price = row.Price });
        }
        db.RemoveRange(remaining.Values);
        return await changes.SaveAsync(owned, ProductChangeKind.PricesChanged, token);
    }
}
