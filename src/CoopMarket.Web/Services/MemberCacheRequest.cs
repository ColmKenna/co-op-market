using System.Security.Claims;

namespace CoopMarket.Web.Services;

/// <summary>Shared HTTP request and claims helpers for per-member in-memory caches.</summary>
internal static class MemberCacheRequest
{
    /// <summary>Whether the request explicitly asks to bypass cached member state.</summary>
    public static bool BypassesCache(HttpRequest request) =>
        request.GetTypedHeaders().CacheControl is { NoCache: true } or { MaxAge.Ticks: <= 0 } ||
        request.Headers.Pragma.Any(value => string.Equals(value, "no-cache", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the non-empty <c>sub</c> claim for the user, or null when absent.</summary>
    public static string? SubjectOf(ClaimsPrincipal user) =>
        user.FindFirstValue("sub") is { Length: > 0 } subject ? subject : null;
}
