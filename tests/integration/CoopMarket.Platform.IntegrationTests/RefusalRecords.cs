using CoopMarket.Modules;
using CoopMarket.Modules.Refusals;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

internal static class RefusalRecords
{
    public static RefusalsDbContext OpenDatabase(string connectionString)
    {
        var options = new DbContextOptionsBuilder<RefusalsDbContext>();
        options.UseSqlServer(connectionString).UseModuleMigrationsHistory(RefusalsDbContext.Schema);
        return new RefusalsDbContext(options.Options);
    }

    public static async Task<List<RefusedRequest>> ReadAsync(string connectionString)
    {
        await using RefusalsDbContext db = OpenDatabase(connectionString);
        return await db.RefusedRequests.OrderBy(refused => refused.Id).ToListAsync();
    }
}
