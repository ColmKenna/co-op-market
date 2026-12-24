using Duende.IdentityServer;

namespace CoopMarket.Accounts;

/// <summary>
///     Lets the application that holds a member's data delete their account, once it has deleted the rest. It signs in as
///     itself. A token that belongs to a person is refused, whatever its scopes.
/// </summary>
internal static class AccountDeletionEndpoint
{
    /// <summary>Allows nothing else.</summary>
    public const string Scope = "accounts.delete";

    private const string PolicyName = "AccountDeletion";

    public static IServiceCollection AddAccountDeletion(this IServiceCollection services)
    {
        services.AddScoped<AccountDeletion>();
        services.AddSingleton<DeletionNoticeSender>();
        services.AddHostedService(provider => provider.GetRequiredService<DeletionNoticeSender>());

        services.AddAuthentication().AddLocalApi(options => options.ExpectedScope = Scope);
        services.AddAuthorizationBuilder().AddPolicy(PolicyName, policy => policy
            .AddAuthenticationSchemes(IdentityServerConstants.LocalApi.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => !context.User.HasClaim(claim => claim.Type == "sub")));
        return services;
    }

    public static void MapAccountDeletion(this IEndpointRouteBuilder app) =>
        app.MapDelete("/api/accounts/{id}", async (
                string id, AccountDeletion deletion, DeletionNoticeSender notices, CancellationToken cancellationToken) =>
            {
                if (await deletion.DeleteAsync(id, cancellationToken) == AccountDeletionResult.IsStaff)
                    return Results.Conflict();

                notices.Wake();
                return Results.NoContent();
            })
            .RequireAuthorization(PolicyName);
}
