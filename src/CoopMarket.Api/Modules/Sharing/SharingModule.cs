using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>What members offer to each other.</summary>
internal static class SharingModule
{
    public const string Name = "Sharing";

    public static IHostApplicationBuilder AddSharingModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<Listings>();
        builder.Services.AddScoped<Projects>();
        builder.Services.AddScoped<ProjectReviews>();
        builder.Services.AddScoped<IMemberDataSource, SharingData>();
        builder.Services.AddScoped<IListingDirectory>(services => services.GetRequiredService<Listings>());
        builder.Services.AddScoped<IProjectDirectory>(services => services.GetRequiredService<Projects>());
        builder.Services.AddScoped<IProjectReputation>(services => services.GetRequiredService<ProjectReviews>());
        builder.AddModuleDatabase<SharingDbContext>(SharingDbContext.Schema, bundleName: "sharing");
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<AlertSender<SharingDbContext>>().DeliverAsync(cancellationToken));
        return builder;
    }
}
