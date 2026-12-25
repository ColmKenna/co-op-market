using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>What members report, and what moderators do about it.</summary>
internal static class ModerationModule
{
    public const string Name = "Moderation";

    public static IHostApplicationBuilder AddModerationModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOptions<ModerationOptions>().BindConfiguration("Moderation")
            .Validate(options => options.HistoryYears is >= 1 and <= 100, "Moderation:HistoryYears must be from 1 to 100.")
            .ValidateOnStart();
        builder.Services.AddScoped<CaseHousekeeping>();
        builder.Services.AddScoped<Cases>();
        builder.Services.AddScoped<ClaimCases>();
        builder.Services.AddScoped<IMemberDataSource, ModerationData>();
        builder.Services.AddScoped<IEscalations>(services => services.GetRequiredService<Cases>());
        builder.Services.AddScoped<IReportedConversations>(services => services.GetRequiredService<Cases>());
        builder.AddModuleDatabase<ModerationDbContext>(ModerationDbContext.Schema, bundleName: "moderation");
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<CaseHousekeeping>().KeepTimeAsync(cancellationToken));
        return builder;
    }
}
