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
        builder.AddModuleDatabase<MembersDbContext>(MembersDbContext.Schema, bundleName: "members");
        builder.Services.AddEveryMinute((services, cancellationToken) =>
            services.GetRequiredService<Verifications>().KeepTimeAsync(cancellationToken));
        return builder;
    }
}
