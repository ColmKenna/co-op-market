using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Pages.Account;

/// <summary>For pages that want the member to have signed in a moment ago, so that nobody can use them on an unlocked phone.</summary>
internal static class FreshSignIn
{
    /// <summary>How long ago the member may have signed in. The API has the same limit.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    public static bool IsFresh(ClaimsPrincipal user, TimeProvider clock) =>
        long.TryParse(user.FindFirstValue("auth_time"), CultureInfo.InvariantCulture, out long signedInAt) &&
        clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(signedInAt) <= MaxAge;

    /// <summary>Asks for the password again, and for the second factor if they use one.</summary>
    /// <param name="returnTo">Where to go afterwards.</param>
    public static IActionResult AskFor(string? returnTo) =>
        new ChallengeResult(
            OpenIdConnectDefaults.AuthenticationScheme,
            new OpenIdConnectChallengeProperties { RedirectUri = returnTo, Prompt = "login" });
}
