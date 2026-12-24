using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without starting the API or Aspire.</summary>
internal sealed class ExchangesDbContextFactory : IDesignTimeDbContextFactory<ExchangesDbContext>
{
    public ExchangesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ExchangesDbContext>();
        options
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=CoopMarketDb_DesignTime;Trusted_Connection=True")
            .UseModuleMigrationsHistory(ExchangesDbContext.Schema);
        return new ExchangesDbContext(options.Options);
    }
}
