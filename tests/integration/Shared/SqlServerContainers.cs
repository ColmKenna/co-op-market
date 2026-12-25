using DotNet.Testcontainers.Containers;
using Testcontainers.MsSql;

namespace CoopMarket.IntegrationTests.Shared;

/// <summary>Starts SQL Server for the tests. Both integration test projects compile this file.</summary>
internal static class SqlServerContainers
{
    private const string Image = "mcr.microsoft.com/mssql/server:2025-latest";
    private const int Attempts = 3;

    /// <summary>
    ///     SQL Server 2025 sometimes crashes in its own code while it starts, before any test has used it. A new container
    ///     then usually works. Any other failure, and a third crash, still fails the tests.
    /// </summary>
    public static Task<MsSqlContainer> StartAsync() => StartAsync(() => new MsSqlBuilder(Image).Build());

    internal static async Task<MsSqlContainer> StartAsync(Func<MsSqlContainer> build)
    {
        for (int attempt = 1; ; attempt++)
        {
            MsSqlContainer container = build();
            try
            {
                await container.StartAsync();
                return container;
            }
            catch (ContainerNotRunningException error) when (attempt < Attempts)
            {
                Console.WriteLine($"SQL Server crashed while starting, attempt {attempt} of {Attempts}: {error.Message}");
                await container.DisposeAsync();
            }
        }
    }
}
