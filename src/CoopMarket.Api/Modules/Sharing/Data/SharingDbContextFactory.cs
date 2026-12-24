using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoopMarket.Api.Modules.Sharing.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without starting the API or Aspire.</summary>
internal sealed class SharingDbContextFactory : IDesignTimeDbContextFactory<SharingDbContext>
{
    public SharingDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SharingDbContext>();
        options
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=CoopMarketDb_DesignTime;Trusted_Connection=True")
            .UseModuleMigrationsHistory(SharingDbContext.Schema);
        return new SharingDbContext(options.Options);
    }
}
