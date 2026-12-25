using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CoopMarket.Admin.IntegrationTests.Infrastructure;

internal static class TokenCleanupHostRemoval
{
    /// <summary>
    ///     Removes the background service that Duende registers once EnableTokenCleanup is on.
    ///     WebApplicationFactory can stop a host whose services aren't running, and that service then throws
    ///     "Not started. Call Start first.", which fails whichever test owns the factory, now and then.
    ///     Production wants the service running; the tests only need the option to still read as enabled.
    /// </summary>
    public static void RemoveTokenCleanupHost(this IServiceCollection services)
    {
        foreach (ServiceDescriptor descriptor in services
                     .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "TokenCleanupHost")
                     .ToList())
            services.Remove(descriptor);
    }
}
