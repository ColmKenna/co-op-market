using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Carts, payment terms, orders, invoices and payments.</summary>
internal static class OrderingModule
{
    public const string Name = "Ordering";

    public static void AddOrderingModule(this IHostApplicationBuilder builder)
    {
        builder.AddModuleDatabase<OrderingDbContext>(OrderingDbContext.Schema, bundleName: "ordering");
        builder.Services.AddScoped<Carts>();
        builder.Services.AddScoped<BuyerAccounts>();
        builder.Services.AddScoped<SellerCredit>();
        builder.Services.AddScoped<Checkout>();
        builder.Services.AddScoped<Orders>();
        builder.Services.AddScoped<OrderChanges>();
        builder.Services.AddEveryMinute(async (services, token) =>
        {
            await services.GetRequiredService<AlertSender<OrderingDbContext>>().DeliverAsync(token);
            await services.GetRequiredService<Orders>().ForgetAsync(token);
        });
        builder.Services.AddScoped<Fulfilment>();
        builder.Services.AddScoped<Dashboards>();
        builder.Services.AddScoped<Payments>();
        builder.Services.AddScoped<LatePayments>();
        builder.Services.AddEveryMinute((services, token) => services.GetRequiredService<LatePayments>().CheckAsync(token));
        builder.Services.AddScoped<WithdrawalSettlement>();
        builder.Services.AddScoped<Aftercare>();
        builder.Services.AddEveryMinute((services, token) => services.GetRequiredService<Aftercare>().CheckAsync(token));
        builder.Services.AddScoped<Ratings>();
        builder.Services.AddScoped<IRatings>(services => services.GetRequiredService<Ratings>());
        builder.Services.AddScoped<GroupPurchaseInvoicing>();
        builder.Services.AddScoped<DocumentMailer>();
        builder.Services.AddEveryMinute((services, token) => services.GetRequiredService<DocumentMailer>().SendWaitingAsync(token));
        builder.Services.AddScoped<IBuyerAccounts>(services => services.GetRequiredService<BuyerAccounts>());
        builder.Services.AddScoped<IMemberDataSource, OrderingData>();
        builder.Services.AddScoped<IOrderingDirectory, OrderingData>();
    }
}
