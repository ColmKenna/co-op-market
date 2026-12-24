using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CoopMarket.Modules.Refusals;

public static class RefusalLogExtensions
{
    /// <summary>Records every refused request in <c>CoopMarketDb</c>. Call it after <c>AddAuthentication</c>.</summary>
    public static IHostApplicationBuilder AddRefusalLog(this IHostApplicationBuilder builder)
    {
        ServiceDescriptor inner = builder.Services.Last(service => service.ServiceType == typeof(IAuthenticationService));
        Type innerType = inner.ImplementationType
                         ?? throw new InvalidOperationException("The authentication service must be registered by type.");

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped<RefusalLog>();
        builder.Services.Replace(ServiceDescriptor.Scoped<IAuthenticationService>(services =>
            new RefusalRecordingAuthenticationService(
                (IAuthenticationService)ActivatorUtilities.CreateInstance(services, innerType),
                services.GetRequiredService<RefusalLog>())));

        return builder.AddModuleDatabase<RefusalsDbContext>(RefusalsDbContext.Schema, bundleName: "security");
    }
}
