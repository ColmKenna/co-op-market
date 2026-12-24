using System.Net.Mail;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Modules;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Member profiles. The sign-in server keeps the accounts and passwords.</summary>
internal static class MembersModule
{
    public const string Name = "Members";

    public static IHostApplicationBuilder AddMembersModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<MemberProfiles>();
        builder.Services.AddScoped<IMemberDirectory>(services => services.GetRequiredService<MemberProfiles>());
        builder.Services.AddOptions<VerificationOptions>().BindConfiguration("Verification")
            .Validate(
                options => options.EvidenceKey.Length >= VerificationOptions.KeyMinLength,
                $"Verification:EvidenceKey must be a random secret of at least {VerificationOptions.KeyMinLength} characters.")
            .ValidateOnStart();
        builder.Services.AddSingleton<EvidenceVault>();
        builder.Services.AddScoped<Verifications>();
        builder.Services.AddScoped<IVerifications>(services => services.GetRequiredService<Verifications>());
        builder.Services.AddOptions<SuspensionOptions>().BindConfiguration("Suspension")
            .Validate(
                options => MailAddress.TryCreate(options.ContactEmail, out _),
                "Suspension:ContactEmail must be the email address where a suspended member can object.")
            .Validate(options => options.HistoryYears is >= 1 and <= 100, "Suspension:HistoryYears must be from 1 to 100.")
            .ValidateOnStart();
        builder.Services.AddScoped<Suspensions>();
        builder.AddModuleDatabase<MembersDbContext>(MembersDbContext.Schema, bundleName: "members");
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Verifications>().KeepTimeAsync(cancellationToken));
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Suspensions>().KeepTimeAsync(cancellationToken));
        return builder;
    }
}
