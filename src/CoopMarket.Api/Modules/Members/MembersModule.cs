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
        return builder.AddModuleDatabase<MembersDbContext>(MembersDbContext.Schema, bundleName: "members");
    }
}
