using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What members arrange with each other, starting with a request for a listing.</summary>
internal static class ExchangesModule
{
    public const string Name = "Exchanges";

    public static IHostApplicationBuilder AddExchangesModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<Requests>();
        builder.Services.AddScoped<Conversations>();
        builder.Services.AddScoped<IOpenRequests>(services => services.GetRequiredService<Requests>());
        builder.AddModuleDatabase<ExchangesDbContext>(ExchangesDbContext.Schema, bundleName: "exchanges");
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Requests>().KeepTimeAsync(cancellationToken));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Conversations>().ReleaseListingsAsync(cancellationToken));
        return builder;
    }
}
