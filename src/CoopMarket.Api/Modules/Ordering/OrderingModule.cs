using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Carts and credit terms, and later the orders and invoices that come from them.</summary>
internal static class OrderingModule
{
    public const string Name = "Ordering";

    public static void AddOrderingModule(this IHostApplicationBuilder builder)
    {
        builder.AddModuleDatabase<OrderingDbContext>(OrderingDbContext.Schema, bundleName: "ordering");
        builder.Services.AddScoped<Carts>();
        builder.Services.AddScoped<BuyerAccounts>();
        builder.Services.AddScoped<IBuyerAccounts>(services => services.GetRequiredService<BuyerAccounts>());
        builder.Services.AddScoped<IMemberDataSource, OrderingData>();
        builder.Services.AddScoped<IOrderingDirectory, OrderingData>();
    }
}
