using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CoopMarket.Api.Data;
using CoopMarket.Api.Features.Catalog;

namespace CoopMarket.Api.UnitTests;

/// <summary>An in-memory SQLite database that holds the sample catalog and lasts until disposed.</summary>
internal sealed class OrderingTestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    private OrderingTestDatabase()
    {
    }

    public static async Task<OrderingTestDatabase> CreateAsync()
    {
        var database = new OrderingTestDatabase();
        await database._connection.OpenAsync();
        await using OrderingDbContext db = database.CreateContext();
        await db.Database.EnsureCreatedAsync();
        await SampleCatalog.SeedAsync(db);
        return database;
    }

    public OrderingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(_connection).Options);

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
