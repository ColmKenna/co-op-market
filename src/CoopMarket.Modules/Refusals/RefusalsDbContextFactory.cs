using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoopMarket.Modules.Refusals;

/// <summary>Lets <c>dotnet ef</c> build the model without starting a site or Aspire.</summary>
internal sealed class RefusalsDbContextFactory : IDesignTimeDbContextFactory<RefusalsDbContext>
{
    public RefusalsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RefusalsDbContext>();
        options
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=CoopMarketDb_DesignTime;Trusted_Connection=True")
            .UseModuleMigrationsHistory(RefusalsDbContext.Schema);
        return new RefusalsDbContext(options.Options);
    }
}
