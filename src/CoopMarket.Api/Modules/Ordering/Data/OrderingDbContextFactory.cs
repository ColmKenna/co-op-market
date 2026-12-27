using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoopMarket.Api.Modules.Ordering.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without starting the API or Aspire.</summary>
internal sealed class OrderingDbContextFactory : IDesignTimeDbContextFactory<OrderingDbContext>
{
    public OrderingDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<OrderingDbContext>();
        options
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=CoopMarketDb_DesignTime;Trusted_Connection=True")
            .UseModuleMigrationsHistory(OrderingDbContext.Schema);
        return new OrderingDbContext(options.Options);
    }
}
