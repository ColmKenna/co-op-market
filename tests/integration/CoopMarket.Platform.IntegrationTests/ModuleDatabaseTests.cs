using CoopMarket.Api;
using CoopMarket.Modules;
using CoopMarket.Modules.Refusals;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers the modules' committed migrations and startup checks against SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ModuleDatabaseTests(SqlServerFixture sqlServer) : IAsyncLifetime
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
            .SqlQuery<string>($"SELECT TABLE_SCHEMA AS Value FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = '__EFMigrationsHistory' ORDER BY TABLE_SCHEMA")
            .ToListAsync();
        Assert.Equal(["alerts", "catalogue", "commerce", "exchanges", "members", "moderation", "ordering", "security", "sharing"], schemas);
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

        await using (WebApplicationFactory<CoopMarketApiEntryPoint> halfMigrated = CreateFactory("Production"))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => halfMigrated.CreateClient());
            Assert.Contains("'sharing' migration bundle", error.Message);
        }

        await MigrateAsync<SharingDbContext>(SharingDbContext.Schema, options => new SharingDbContext(options));
        await MigrateAsync<ExchangesDbContext>(ExchangesDbContext.Schema, options => new ExchangesDbContext(options));
        await MigrateAsync<AlertsDbContext>(AlertsDbContext.Schema, options => new AlertsDbContext(options));
        await MigrateAsync<ModerationDbContext>(ModerationDbContext.Schema, options => new ModerationDbContext(options));
        await MigrateAsync<CatalogueDbContext>(CatalogueDbContext.Schema, options => new CatalogueDbContext(options));
        await MigrateAsync<CommerceDbContext>(CommerceDbContext.Schema, options => new CommerceDbContext(options));
        await MigrateAsync<OrderingDbContext>(OrderingDbContext.Schema, options => new OrderingDbContext(options));

        await using (RefusalsDbContext db = RefusalRecords.OpenDatabase(_connectionString))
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

        var catalogueOptions = new DbContextOptionsBuilder<CatalogueDbContext>();
        catalogueOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(CatalogueDbContext.Schema);
        using var catalogueDb = new CatalogueDbContext(catalogueOptions.Options);
        Assert.False(catalogueDb.Database.HasPendingModelChanges());

        var commerceOptions = new DbContextOptionsBuilder<CommerceDbContext>();
        commerceOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(CommerceDbContext.Schema);
        using var commerceDb = new CommerceDbContext(commerceOptions.Options);
        Assert.False(commerceDb.Database.HasPendingModelChanges());

        var orderingOptions = new DbContextOptionsBuilder<OrderingDbContext>();
        orderingOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(OrderingDbContext.Schema);
        using var orderingDb = new OrderingDbContext(orderingOptions.Options);
        Assert.False(orderingDb.Database.HasPendingModelChanges());

        var alertsOptions = new DbContextOptionsBuilder<AlertsDbContext>();
        alertsOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(AlertsDbContext.Schema);
        using var alertsDb = new AlertsDbContext(alertsOptions.Options);
        Assert.False(alertsDb.Database.HasPendingModelChanges());

        var exchangesOptions = new DbContextOptionsBuilder<ExchangesDbContext>();
        exchangesOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(ExchangesDbContext.Schema);
        using var exchangesDb = new ExchangesDbContext(exchangesOptions.Options);
        Assert.False(exchangesDb.Database.HasPendingModelChanges());

        var moderationOptions = new DbContextOptionsBuilder<ModerationDbContext>();
        moderationOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(ModerationDbContext.Schema);
        using var moderationDb = new ModerationDbContext(moderationOptions.Options);
        Assert.False(moderationDb.Database.HasPendingModelChanges());

        var sharingOptions = new DbContextOptionsBuilder<SharingDbContext>();
        sharingOptions.UseSqlServer(_connectionString).UseModuleMigrationsHistory(SharingDbContext.Schema);
        using var sharingDb = new SharingDbContext(sharingOptions.Options);
        Assert.False(sharingDb.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Should_ApplyAndRollBackIndexMigrationsCleanly_When_MigratingOnSqlServer()
    {
        await VerifyMigrationRoundTripAsync<MembersDbContext>(
            MembersDbContext.Schema,
            options => new MembersDbContext(options),
            previousMigration: "20261226225749_AddAccountPause");
        await VerifyMigrationRoundTripAsync<AlertsDbContext>(
            AlertsDbContext.Schema,
            options => new AlertsDbContext(options),
            previousMigration: "20261224174735_AddAlerts");
        await VerifyMigrationRoundTripAsync<ExchangesDbContext>(
            ExchangesDbContext.Schema,
            options => new ExchangesDbContext(options),
            previousMigration: "20261225152803_AddClaims");
        await VerifyMigrationRoundTripAsync<ModerationDbContext>(
            ModerationDbContext.Schema,
            options => new ModerationDbContext(options),
            previousMigration: "20261224225616_ReviewEscalations");
    }

    [Fact]
    public Task Should_RollBackCreditTermsToCartsAndReapply_When_MigratingOrderingOnSqlServer() =>
        VerifyMigrationRoundTripAsync<OrderingDbContext>(
            OrderingDbContext.Schema,
            options => new OrderingDbContext(options),
            previousMigration: "20261227201436_AddCarts");

    private async Task VerifyMigrationRoundTripAsync<TContext>(
        string schema,
        Func<DbContextOptions<TContext>, TContext> create,
        string previousMigration)
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>();
        options.UseSqlServer(_connectionString).UseModuleMigrationsHistory(schema);
        await using TContext db = create(options.Options);

        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previousMigration);
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());

        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    private async Task MigrateAsync<TContext>(string schema, Func<DbContextOptions<TContext>, TContext> create)
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>();
        options.UseSqlServer(_connectionString).UseModuleMigrationsHistory(schema);
        await using TContext db = create(options.Options);
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.MigrateAsync();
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
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", Guid.NewGuid().ToString("N"));
            builder.UseSetting("Suspension:ContactEmail", "help@example.com");
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
        });
}
