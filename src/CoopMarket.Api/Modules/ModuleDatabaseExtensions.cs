using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules;

/// <summary>
///     Gives a module its own schema in the API's one database. Each module has its own context and
///     migration history, so its tables can change without touching another module's.
/// </summary>
internal static class ModuleDatabaseExtensions
{
    public const string ConnectionName = "CoopMarketDb";

    private const string MigrationsHistoryTable = "__EFMigrationsHistory";

    /// <param name="builder">The API's builder.</param>
    /// <param name="schema">The module's schema, which its context also sets as the default schema.</param>
    /// <param name="bundleName">The module's name in <c>scripts/Create-MigrationBundles.ps1</c>.</param>
    public static IHostApplicationBuilder AddModuleDatabase<TContext>(
        this IHostApplicationBuilder builder,
        string schema,
        string bundleName)
        where TContext : DbContext
    {
        builder.AddSqlServerDbContext<TContext>(
            ConnectionName,
            configureDbContextOptions: options => options.UseModuleMigrationsHistory(schema));
        builder.Services.AddHostedService(services => new ModuleDatabaseInitializer<TContext>(
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<IHostEnvironment>(),
            bundleName));
        return builder;
    }

    public static DbContextOptionsBuilder UseModuleMigrationsHistory(this DbContextOptionsBuilder options, string schema) =>
        options.UseSqlServer(sqlServer => sqlServer.MigrationsHistoryTable(MigrationsHistoryTable, schema));
}
