using Duende.IdentityServer;
using Microsoft.AspNetCore.Authorization;

namespace CoopMarket.Accounts;

/// <summary>
///     Limits an endpoint to another server that signs in as itself, with a token for one scope. A token that belongs to a
///     person is refused, whatever its scopes.
/// </summary>
internal static class ServerAccess
{
    /// <param name="services">Where to add it.</param>
    /// <param name="scope">The scope to ask for. It is also the name of the policy.</param>
    public static void AddServerPolicy(this IServiceCollection services, string scope)
    {
        string scheme = $"{IdentityServerConstants.LocalApi.AuthenticationScheme}:{scope}";
        services.AddAuthentication().AddLocalApi(scheme, options => options.ExpectedScope = scope);
        services.AddAuthorizationBuilder().AddPolicy(scope, policy => policy
            .AddAuthenticationSchemes(scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => !context.User.HasClaim(claim => claim.Type == "sub")));
    }
}
