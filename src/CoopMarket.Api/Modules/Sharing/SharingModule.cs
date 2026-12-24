using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>What members offer to each other.</summary>
internal static class SharingModule
{
    public const string Name = "Sharing";

    public static IHostApplicationBuilder AddSharingModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<Listings>();
        builder.Services.AddSingleton<PhotoCleaner>();
        return builder.AddModuleDatabase<SharingDbContext>(SharingDbContext.Schema, bundleName: "sharing");
    }
}
