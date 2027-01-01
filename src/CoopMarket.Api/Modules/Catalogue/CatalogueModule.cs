using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Catalogue;

internal static class CatalogueModule
{
    public const string Name = "Catalogue";

    public static void AddCatalogueModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<CategoryTreeCache>();
        builder.Services.AddScoped<SellerCatalogues>();
        builder.Services.AddScoped<ProductChanges>();
        builder.Services.AddScoped<ProductMutations>();
        builder.Services.AddScoped<InventoryMutations>();
        builder.AddModuleDatabase<CatalogueDbContext>(CatalogueDbContext.Schema, bundleName: "catalogue");
        builder.Services.AddScoped<BuyerSellers>();
        builder.Services.AddScoped<RestockNotifications>();
        builder.Services.AddScoped<BulkPurchaseRequests>();
        builder.Services.AddScoped<BuyingGroupLifecycle>();
        builder.Services.AddScoped<GroupOrderFulfilment>();
        builder.Services.AddEveryMinute(async (services, token) =>
        {
            await services.GetRequiredService<RestockNotifications>().QueueReadyAsync(null, token);
            await services.GetRequiredService<BuyingGroupLifecycle>().CheckAsync(token);
            await services.GetRequiredService<BulkPurchaseRequests>().CheckDeadlinesAsync(token);
            await services.GetRequiredService<GroupOrderFulfilment>().EnsurePendingInvoicesAsync(token);
            await services.GetRequiredService<GroupOrderFulfilment>().CheckAutoCompleteAsync(token);
            await services.GetRequiredService<AlertSender<CatalogueDbContext>>().DeliverAsync(token);
        });
        builder.Services.AddScoped<IMemberDataSource, CatalogueData>();
        builder.Services.AddScoped<ICatalogueDirectory, CatalogueData>();
    }
}
