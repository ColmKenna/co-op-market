using System.Security.Claims;

namespace CoopMarket.Web.Services;

internal static class ClaimsPrincipalExtensions
{
    private const string DisplayNameClaimType = "nickname";

    /// <summary>Gets the signed-in member's public display name when the account has one.</summary>
    public static bool TryGetDisplayName(this ClaimsPrincipal user, out string displayName)
    {
        if (user.FindFirstValue(DisplayNameClaimType) is { Length: > 0 } value)
        {
            displayName = value;
            return true;
        }

        displayName = string.Empty;
        return false;
    }

    /// <summary>Whether the signed-in account has a public display name and can have a member profile.</summary>
    public static bool HasDisplayName(this ClaimsPrincipal user) =>
        user.TryGetDisplayName(out _);
}
