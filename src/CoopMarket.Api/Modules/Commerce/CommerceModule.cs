using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Marketplace roles, business profiles and salesperson affiliations.</summary>
internal static class CommerceModule
{
    public const string Name = "Commerce";

    public static IHostApplicationBuilder AddCommerceModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<CommerceProfiles>();
        builder.Services.AddScoped<Affiliations>();
        builder.Services.AddScoped<SalesPipeline>();
        builder.Services.AddScoped<SalesReports>();
        builder.Services.AddScoped<Territories>();
        builder.Services.AddScoped<TradeLocations>();
        builder.Services.AddScoped<Meetings>();
        builder.Services.AddScoped<ICommerceDirectory>(services => services.GetRequiredService<CommerceProfiles>());
        builder.Services.AddScoped<IMemberDataSource, CommerceData>();
        builder.AddModuleDatabase<CommerceDbContext>(CommerceDbContext.Schema, bundleName: "commerce");
        builder.Services.AddEveryMinute(async (services, cancellationToken) =>
        {
            Meetings meetings = services.GetRequiredService<Meetings>();
            await meetings.ExpirePendingAsync(cancellationToken);
            await meetings.CheckElapsedMeetingsAsync(cancellationToken);
            await services.GetRequiredService<AlertSender<CommerceDbContext>>().DeliverAsync(cancellationToken);
        });
        return builder;
    }
}
