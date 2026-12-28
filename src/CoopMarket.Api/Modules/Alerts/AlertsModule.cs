using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Tells members what happened. Other modules send alerts with <see cref="OutgoingAlert" />.</summary>
internal static class AlertsModule
{
    public const string Name = "Alerts";

    public static IHostApplicationBuilder AddAlertsModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<AlertBatchDelivery>();
        builder.Services.AddScoped<AlertInbox>();
        builder.Services.AddScoped<AlertEmailPreferences>();
        builder.Services.AddScoped<AlertEmailDispatcher>();
        builder.Services.AddScoped<IMemberDataSource, AlertsData>();
        builder.Services.AddScoped(typeof(AlertSender<>));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<AlertEmailDispatcher>().SendWaitingAsync(cancellationToken));
        return builder.AddModuleDatabase<AlertsDbContext>(AlertsDbContext.Schema, bundleName: "alerts");
    }
}
