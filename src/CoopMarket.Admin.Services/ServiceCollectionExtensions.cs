using CoopMarket.Services.Apis;
using CoopMarket.Services.ApiScopes;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Clients;
using CoopMarket.Services.Diagnostics;
using CoopMarket.Services.Grants;
using CoopMarket.Services.IdentityResources;
using CoopMarket.Services.Roles;
using CoopMarket.Services.Scopes;
using CoopMarket.Services.SecretReveals;
using CoopMarket.Services.Users;
using CoopMarket.Services.Validation;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
///     Registers every IdentityServer admin-console service the Razor Pages host consumes. The host is
///     still responsible for registering an implementation of each port this library defines
///     (<see cref="IIdentityUserAdministrationStore" />, <see cref="IRoleAdministrationStore" />,
///     <see cref="IAdminAuditStore" />, <see cref="ISecretRevealStore" />,
///     <see cref="IIdentityDiagnosticsStore" />, <see cref="IConfigurationStoreCacheInvalidator" />)
///     before resolving any of these services from the container.
/// </summary>
public static class IdentityServerAdminServicesCollectionExtensions
{
    public static IServiceCollection AddIdentityServerAdminServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(BackChannelLogoutPolicy.Strict);
        services.AddSingleton<ReservedClaimTypePolicy>();

        services.AddScoped<IApiResourceListService, ApiResourceListService>();
        services.AddScoped<IApiResourceEditorService, ApiResourceEditorService>();
        services.AddScoped<IScopeUsageService, ScopeUsageService>();
        services.AddScoped<IApiScopeListService, ApiScopeListService>();
        services.AddScoped<IApiScopeEditorService, ApiScopeEditorService>();
        services.AddScoped<IClientListService, ClientListService>();
        services.AddSingleton<IClientPresetService, ClientPresetService>();
        // One ClientDetailsService per request, surfaced through five per-concern interfaces. The
        // concrete registration is what makes them share an instance - and therefore one EF
        // ChangeTracker. Registering each interface independently would give every one its own.
        services.AddScoped<ClientDetailsService>();
        services.AddScoped<IClientOverviewService>(sp => sp.GetRequiredService<ClientDetailsService>());
        services.AddScoped<IClientAuthenticationService>(sp => sp.GetRequiredService<ClientDetailsService>());
        services.AddScoped<IClientPermissionsService>(sp => sp.GetRequiredService<ClientDetailsService>());
        services.AddScoped<IClientSecretsService>(sp => sp.GetRequiredService<ClientDetailsService>());
        services.AddScoped<IClientTokenSettingsService>(sp => sp.GetRequiredService<ClientDetailsService>());
        services.AddScoped<IClientCreateService, ClientCreateService>();
        services.AddScoped<IGrantListService, GrantListService>();
        services.AddScoped<IIdentityResourceListService, IdentityResourceListService>();
        services.AddScoped<IIdentityResourceEditorService, IdentityResourceEditorService>();
        services.AddScoped<IUserListService, UserListService>();
        services.AddScoped<IUserCreateService, UserCreateService>();
        services.AddScoped<IUserDetailsService, UserDetailsService>();
        services.AddScoped<IAuditLogListService, AuditLogListService>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IDiagnosticsService, DiagnosticsService>();
        services.AddScoped<ISecretRevealService, SecretRevealService>();
        services.AddScoped<IRoleService, RoleService>();

        return services;
    }
}