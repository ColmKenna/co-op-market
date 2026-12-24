using System.Security.Claims;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Validation;

namespace CoopMarket.Accounts;

/// <summary>
///     Tells an application, in its identity token, whether to keep the member signed in. A profile service
///     can't, because IdentityServer doesn't ask it about identity tokens that come with an access token.
/// </summary>
public sealed class AccountClaimsService(IProfileService profile, ILogger<DefaultClaimsService> logger)
    : DefaultClaimsService(profile, logger)
{
    public override async Task<IReadOnlyCollection<Claim>> GetIdentityTokenClaimsAsync(
        ClaimsPrincipal subject,
        ResourceValidationResult resources,
        bool includeAllIdentityClaims,
        ValidatedRequest request,
        CancellationToken cancellationToken)
    {
        IReadOnlyCollection<Claim> claims =
            await base.GetIdentityTokenClaimsAsync(subject, resources, includeAllIdentityClaims, request, cancellationToken);
        return subject.FindFirst(AccountSignInManager.RememberMeClaim) is { } rememberMe
            ? [.. claims, rememberMe]
            : claims;
    }
}
