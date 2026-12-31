using System.Security.Claims;

namespace CoopMarket.Api.Auth;

/// <summary>
///     Shared authorization policy constants and scope checks for <c>CoopMarket.Api</c>.
/// </summary>
public static class CoopMarketAuthPolicies
{
    public const string ApiScopePolicy = "CoopMarketApiScope";
    public const string AdminApiScopePolicy = "CoopMarketAdminApiScope";
    public const string ModeratorPolicy = "CoopMarketModerator";
    public const string RequiredScope = "api";
    public const string SysAdminRole = "SysAdmin";
    public const string ModeratorRole = "Moderator";
    public const string CommunityChampionRole = "CommunityChampion";

    /// <summary>Whether someone moderates or runs the site, and so sees what a suspension hides.</summary>
    public static bool IsStaff(ClaimsPrincipal user) =>
        user.HasClaim("role", ModeratorRole) || user.HasClaim("role", SysAdminRole);

    public static bool HasRequiredScope(ClaimsPrincipal user) =>
        user.FindAll("scope").Any(claim =>
            claim.Value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(RequiredScope, StringComparer.Ordinal));
}
