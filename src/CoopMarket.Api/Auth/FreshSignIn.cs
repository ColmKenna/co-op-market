using System.Globalization;
using System.Security.Claims;

namespace CoopMarket.Api.Auth;

/// <summary>Protects what someone who finds an unlocked phone must not do, because they can't enter the password.</summary>
internal static class FreshSignIn
{
    /// <summary>How long ago the member may have signed in.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    /// <returns>Null when the member signed in a moment ago, and otherwise the answer that asks for it, which RFC 9470 defines.</returns>
    public static IResult? Require(ClaimsPrincipal user, HttpContext context, TimeProvider clock)
    {
        if (long.TryParse(user.FindFirstValue("auth_time"), CultureInfo.InvariantCulture, out long signedInAt) &&
            clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(signedInAt) <= MaxAge)
            return null;

        context.Response.Headers.WWWAuthenticate =
            $"Bearer error=\"insufficient_user_authentication\", max_age=\"{MaxAge.TotalSeconds}\"";
        return Results.StatusCode(StatusCodes.Status401Unauthorized);
    }
}
