using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>
///     Starts one SQL Server container for the tests that need one. Set <c>TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE</c>,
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

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SQL Server";
}
