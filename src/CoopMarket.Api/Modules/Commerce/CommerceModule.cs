using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Marketplace roles and business profiles.</summary>
internal static class CommerceModule
{
    public const string Name = "Commerce";

    public static IHostApplicationBuilder AddCommerceModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<CommerceProfiles>();
        builder.Services.AddScoped<ICommerceDirectory>(services => services.GetRequiredService<CommerceProfiles>());
        builder.Services.AddScoped<IMemberDataSource, CommerceData>();
        builder.AddModuleDatabase<CommerceDbContext>(CommerceDbContext.Schema, bundleName: "commerce");
        return builder;
    }
}
