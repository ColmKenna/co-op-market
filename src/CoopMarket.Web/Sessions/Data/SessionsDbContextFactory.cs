using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoopMarket.Web.Sessions.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without starting the website or Aspire.</summary>
internal sealed class SessionsDbContextFactory : IDesignTimeDbContextFactory<SessionsDbContext>
{
    public SessionsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SessionsDbContext>();
        options
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=CoopMarketDb_DesignTime;Trusted_Connection=True")
            .UseModuleMigrationsHistory(SessionsDbContext.Schema);
        return new SessionsDbContext(options.Options);
    }
}
