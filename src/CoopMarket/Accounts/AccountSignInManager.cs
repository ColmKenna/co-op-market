using System.Security.Claims;
using CoopMarket.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CoopMarket.Accounts;

/// <summary>
///     Records in the session whether the member asked to be remembered, so that
///     <see cref="AccountClaimsService" /> can tell applications.
/// </summary>
public sealed class AccountSignInManager(
    UserManager<ApplicationUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
    IOptions<IdentityOptions> options,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation)
    : SignInManager<ApplicationUser>(
        userManager, contextAccessor, claimsFactory, options, logger, schemes, confirmation)
{
    public const string RememberMeClaim = "remember_me";

    public override Task SignInWithClaimsAsync(
        ApplicationUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims) =>
        base.SignInWithClaimsAsync(
            user,
            authenticationProperties,
            authenticationProperties?.IsPersistent == true
                ? additionalClaims.Append(new Claim(RememberMeClaim, "true", ClaimValueTypes.Boolean))
                : additionalClaims);
}
