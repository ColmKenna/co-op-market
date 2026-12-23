using Microsoft.EntityFrameworkCore;
using CoopMarket.Api.Data;

namespace CoopMarket.Api.Features.Catalog;

/// <summary>Catalog items for local development.</summary>
internal static class SampleCatalog
{
    public static readonly Guid StarterPackId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    public static readonly Guid ProLicenseId = Guid.Parse("11111111-1111-1111-1111-111111111102");
    public static readonly Guid EnterpriseSupportId = Guid.Parse("11111111-1111-1111-1111-111111111103");

    /// <summary>Fills an empty catalog, and leaves one that already has items alone.</summary>
    public static async Task SeedAsync(OrderingDbContext db, CancellationToken cancellationToken = default)
    {
        if (await db.CatalogItems.AnyAsync(cancellationToken))
            return;

        db.CatalogItems.AddRange(
            new CatalogItem { Id = StarterPackId, Sku = "SKU-100", Name = "CoopMarket Starter Pack", UnitPrice = 49.00m },
            new CatalogItem { Id = ProLicenseId, Sku = "SKU-200", Name = "CoopMarket Pro Seat", UnitPrice = 149.00m },
            new CatalogItem { Id = EnterpriseSupportId, Sku = "SKU-300", Name = "Enterprise Support Add-On", UnitPrice = 499.00m });
        await db.SaveChangesAsync(cancellationToken);
    }
}
