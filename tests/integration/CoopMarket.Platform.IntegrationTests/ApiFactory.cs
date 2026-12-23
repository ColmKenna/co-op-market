using CoopMarket.Api;
using CoopMarket.Api.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

internal static class ApiFactory
{
    /// <summary>
    ///     Starts without the modules' databases, for tests of the API's own endpoints and security. The
    ///     databases are covered in <see cref="ModuleDatabaseTests" />.
    /// </summary>
    public static IWebHostBuilder WithoutModuleDatabases(this IWebHostBuilder builder) =>
        builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", "Server=unused.invalid")
            .ConfigureTestServices(services =>
            {
                foreach (ServiceDescriptor initializer in services
                             .Where(service => service.ImplementationFactory?.Method.ReturnType is { IsGenericType: true } type &&
                                               type.GetGenericTypeDefinition() == typeof(ModuleDatabaseInitializer<>))
                             .ToArray())
                    services.Remove(initializer);
            });

    public static WebApplicationFactory<CoopMarketApiEntryPoint> Create(bool testAuthentication = true) =>
        new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.WithoutModuleDatabases();
            if (testAuthentication)
                builder.UseTestAuthentication();
        });
}
