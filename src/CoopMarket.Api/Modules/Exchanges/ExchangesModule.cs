using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What members arrange with each other, starting with a request for a listing.</summary>
internal static class ExchangesModule
{
    public const string Name = "Exchanges";

    public static IHostApplicationBuilder AddExchangesModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<Requests>();
        builder.Services.AddScoped<IMemberDataSource, ExchangesData>();
        builder.Services.AddScoped<ExchangeWriter>();
        builder.Services.AddScoped<ListingUpdates>();
        builder.Services.AddScoped<Conversations>();
        builder.Services.AddScoped<IConversationDirectory>(services => services.GetRequiredService<Conversations>());
        builder.Services.AddOptions<SharingPaymentOptions>().BindConfiguration("SharingPayments")
            .Validate(
                options => options.CommissionPercent is >= 0 and <= SharingPaymentOptions.MaxCommissionPercent,
                $"SharingPayments:CommissionPercent must be from 0 to {SharingPaymentOptions.MaxCommissionPercent}.")
            .ValidateOnStart();
        builder.Services.AddHttpClient<ISharingCheckout, StripeCheckout>();
        builder.Services.AddScoped<SharingPayments>();
        builder.Services.AddEveryMinute((services, token) =>
            services.GetRequiredService<SharingPayments>().CheckDueAsync(token));
        builder.Services.AddHttpClient<StripeApi>();
        builder.Services.AddScoped<IPayoutProvider, StripePayouts>();
        builder.Services.AddScoped<Payouts>();
        builder.Services.AddEveryMinute((services, token) =>
            services.GetRequiredService<Payouts>().KeepTimeAsync(token));
        builder.Services.AddScoped<IRefundProvider, StripeRefunds>();
        builder.Services.AddScoped<SharingRefunds>();
        builder.Services.AddScoped<IRefundDesk>(services => services.GetRequiredService<SharingRefunds>());
        builder.Services.AddEveryMinute((services, token) =>
            services.GetRequiredService<SharingRefunds>().KeepTimeAsync(token));
        builder.Services.AddScoped<Loans>();
        builder.Services.AddScoped<Claims>();
        builder.Services.AddScoped<IClaimDesk, ClaimDesk>();
        builder.Services.AddScoped<MemberExchanges>();
        builder.Services.AddScoped<IMemberExchanges>(services => services.GetRequiredService<MemberExchanges>());
        builder.Services.AddScoped<Reviews>();
        builder.Services.AddScoped<IReputation>(services => services.GetRequiredService<Reviews>());
        builder.Services.AddScoped<IOpenRequests>(services => services.GetRequiredService<Requests>());
        builder.AddModuleDatabase<ExchangesDbContext>(ExchangesDbContext.Schema, bundleName: "exchanges");
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Requests>().KeepTimeAsync(cancellationToken));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<ListingUpdates>().ApplyAsync(cancellationToken));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Loans>().KeepTimeAsync(cancellationToken));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<MemberExchanges>().EraseMessagesAsync(cancellationToken));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Claims>().DeleteOldAsync(cancellationToken));
        return builder;
    }
}
