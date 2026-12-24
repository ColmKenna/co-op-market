using CoopMarket.Data;
using CoopMarket.Data.Adapters;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Diagnostics;
using CoopMarket.Services.Roles;
using CoopMarket.Services.SecretReveals;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Authorization;

namespace CoopMarket.Configuration;

internal static class AdminPagesConfigurationExtensions
{
    internal static IServiceCollection AddAdminPagesAndServices(this IServiceCollection services)
    {
        services.AddAuthorization(options =>
        {
            options.AddPolicy("SysAdminOnly", policy => policy.RequireRole(Config.SysAdminRole));

            // Protection by omission. An endpoint that declares no authorisation is denied rather
            // than served, so a page added outside the /Admin convention fails closed. Everything
            // meant to be reachable anonymously says so: the [AllowAnonymous] pages under /Account
            // and /Error, the root redirect below, and the health endpoints in ServiceDefaults.
            // Duende's protocol endpoints are unaffected — UseIdentityServer runs before
            // UseAuthorization and terminates those requests first.
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        services.AddRazorPages(options => { options.Conventions.AuthorizeFolder("/Admin", "SysAdminOnly"); });

        services.AddIdentityServerAdminServices();

        // Host-owned adapters for the persistence ports the admin-services library defines. The library
        // stays free of any reference to ApplicationDbContext/ApplicationUser; these are the only classes
        // that bridge the two.
        services.AddScoped<IIdentityUserAdministrationStore, EfIdentityUserAdministrationStore>();
        services.AddScoped<IRoleAdministrationStore, EfRoleAdministrationStore>();
        services.AddScoped<IAdminAuditStore, EfAdminAuditStore>();
        services.AddScoped<ISecretRevealStore, EfSecretRevealStore>();
        services.AddScoped<IIdentityDiagnosticsStore, EfIdentityDiagnosticsStore>();
        services.AddSingleton<IConfigurationStoreCacheInvalidator, DuendeConfigurationStoreCacheInvalidator>();

        services.AddScoped<IDatabaseSchemaReadinessValidator, DatabaseSchemaReadinessValidator>();

        return services;
    }
}
