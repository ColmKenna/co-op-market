using CoopMarket.Api;
using CoopMarket.Api.Modules;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>
///     Starts one SQL Server container for the class. Set <c>TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE</c>,
///     with a <c>{database}</c> placeholder, to use an existing server instead.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;
    private string? _template = Environment.GetEnvironmentVariable("TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE");

    public async Task InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_template))
            return;

        _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").Build();
        await _container.StartAsync();
        _template = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "{database}",
            TrustServerCertificate = true
        }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public string ConnectionStringFor(string database) => _template!.Replace("{database}", database, StringComparison.Ordinal);
}

/// <summary>Covers the modules' committed migrations and startup checks against SQL Server.</summary>
public sealed class ModuleDatabaseTests(SqlServerFixture sqlServer) : IClassFixture<SqlServerFixture>, IAsyncLifetime
{
    private readonly string _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using MembersDbContext db = CreateContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_KeepMigrationHistoryInTheModuleSchema_When_StartedInDevelopment()
    {
        // Twice, because a restart meets a database that is already up to date.
        for (int run = 0; run < 2; run++)
        {
            await using WebApplicationFactory<CoopMarketApiEntryPoint> factory = CreateFactory("Development");
            using HttpClient client = factory.CreateClient();
        }

        await using MembersDbContext db = CreateContext();
        List<string> schemas = await db.Database
            .SqlQuery<string>($"SELECT TABLE_SCHEMA AS Value FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = '__EFMigrationsHistory'")
            .ToListAsync();
        Assert.Equal(["members"], schemas);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Should_RefuseToStartUntilMigrated_When_NotInDevelopment()
    {
        await using (WebApplicationFactory<CoopMarketApiEntryPoint> unmigrated = CreateFactory("Production"))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => unmigrated.CreateClient());
            Assert.Contains("InitialCreate", error.Message);
            Assert.Contains("'members' migration bundle", error.Message);
        }

        await using (MembersDbContext db = CreateContext())
            await db.Database.MigrateAsync();

        await using WebApplicationFactory<CoopMarketApiEntryPoint> migrated = CreateFactory("Production");
        using HttpClient client = migrated.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/api/v1/info");
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public void Should_HaveAMigrationForEveryModelChange()
    {
        using MembersDbContext db = CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private MembersDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MembersDbContext>();
        options.UseSqlServer(_connectionString).UseModuleMigrationsHistory(MembersDbContext.Schema);
        return new MembersDbContext(options.Options);
    }

    private WebApplicationFactory<CoopMarketApiEntryPoint> CreateFactory(string environment) =>
        new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
        });
}
