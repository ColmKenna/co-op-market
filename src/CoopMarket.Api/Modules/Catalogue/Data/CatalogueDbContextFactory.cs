using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoopMarket.Api.Modules.Catalogue.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without starting the API or Aspire.</summary>
internal sealed class CatalogueDbContextFactory : IDesignTimeDbContextFactory<CatalogueDbContext>
{
    public CatalogueDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CatalogueDbContext>();
        options
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=CoopMarketDb_DesignTime;Trusted_Connection=True")
            .UseModuleMigrationsHistory(CatalogueDbContext.Schema);
        return new CatalogueDbContext(options.Options);
    }
}
