using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

namespace CoopMarket.Api.Auth;

internal static class EndpointActorExtensions
{
    public static bool TryGetAccountId(this ClaimsPrincipal user, [NotNullWhen(true)] out string? accountId)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (user.FindFirstValue("sub") is { Length: > 0 } value)
        {
            accountId = value;
            return true;
        }

        accountId = null;
        return false;
    }

    public static string? GetAccountId(this ClaimsPrincipal user) =>
        user.TryGetAccountId(out string? accountId) ? accountId : null;
}
