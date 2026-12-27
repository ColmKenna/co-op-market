using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Catalogue;

internal static class CatalogueModule
{
    public const string Name = "Catalogue";

    public static void AddCatalogueModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<ProductChanges>();
        builder.AddModuleDatabase<CatalogueDbContext>(CatalogueDbContext.Schema, bundleName: "catalogue");
        builder.Services.AddScoped<IMemberDataSource, CatalogueData>();
        builder.Services.AddScoped<ICatalogueDirectory, CatalogueData>();
    }
}
