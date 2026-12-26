using System.Security.Claims;

namespace CoopMarket.Web.Services;

public sealed record ActiveCommerceState(CommerceProfileDto Profile, CommerceRole? ActiveRole);

/// <summary>Caches the signed-in member's marketplace roles and active role for the current HTTP request.</summary>
public sealed class ActiveCommerceSession(CoopMarketApiClient apiClient, RoleSessionCookie cookie)
{
    private const int MaxRememberedUrlLength = 500;

    private static readonly object FetchItemKey = new();
    private static readonly object ActiveRoleItemKey = new();

    public void Prefetch(HttpContext context)
    {
        if (context.Items.ContainsKey(FetchItemKey) || !CanHaveProfile(context))
            return;

        context.Items[FetchItemKey] = FetchAsync(context, CancellationToken.None);
    }

    public async Task WaitIfPrefetchedAsync(HttpContext context)
    {
        if (context.Items.TryGetValue(FetchItemKey, out object? existing) && existing is Task<ApiResult<ActiveCommerceState>> task)
            await task;
    }

    public Task<ApiResult<ActiveCommerceState>> GetResultAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Items.TryGetValue(FetchItemKey, out object? existing) && existing is Task<ApiResult<ActiveCommerceState>> task)
            return task;

        Task<ApiResult<ActiveCommerceState>> started = FetchAsync(context, cancellationToken);
        context.Items[FetchItemKey] = started;
        return started;
    }

    public async Task<ActiveCommerceState?> GetAsync(HttpContext context, CancellationToken cancellationToken) =>
        (await GetResultAsync(context, cancellationToken)).Value;

    public static CommerceRole? TryGetCurrentRole(HttpContext context, RoleSessionCookie cookie) =>
        context.Items.TryGetValue(ActiveRoleItemKey, out object? value) && value is CommerceRole role
            ? role
            : cookie.Read(context)?.ActiveRole;

    public void SwitchTo(
        HttpContext context,
        CommerceRole targetRole,
        CommerceRole? previousRole,
        string? currentLocalUrl,
        out string? restoredDestination)
    {
        restoredDestination = null;
        string accountId = context.User.FindFirstValue("sub") ?? "";
        string sessionId = context.User.FindFirstValue("sid") ?? "";

        RoleSessionState? existing = cookie.Read(context);
        Dictionary<CommerceRole, string> lastUrls = existing?.LastReturnUrlByRole is { } saved
            ? new Dictionary<CommerceRole, string>(saved)
            : [];

        if (previousRole is { } prev && prev != targetRole && IsRememberableUrl(currentLocalUrl))
            lastUrls[prev] = currentLocalUrl!;

        if (lastUrls.TryGetValue(targetRole, out string? remembered) && IsRememberableUrl(remembered))
            restoredDestination = remembered;

        cookie.Write(context, new RoleSessionState(accountId, sessionId, targetRole, lastUrls));
        context.Items[ActiveRoleItemKey] = targetRole;
    }

    public void SetInitialRoleIfUnset(HttpContext context, CommerceRole? defaultRole)
    {
        if (defaultRole is not { } role || context.User.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return;

        if (cookie.Read(context) is not null)
            return;

        string sessionId = context.User.FindFirstValue("sid") ?? "";
        cookie.Write(context, new RoleSessionState(accountId, sessionId, role, []));
        context.Items[ActiveRoleItemKey] = role;
    }

    public static bool IsRememberableUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        url.Length <= MaxRememberedUrlLength &&
        url.StartsWith('/') &&
        !url.StartsWith("//", StringComparison.Ordinal) &&
        !url.StartsWith("/\\", StringComparison.Ordinal) &&
        !url.StartsWith("/commerce/switch-role", StringComparison.OrdinalIgnoreCase) &&
        !url.StartsWith("/account/", StringComparison.OrdinalIgnoreCase);

    private static bool CanHaveProfile(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true &&
        context.User.FindFirstValue("nickname") is { Length: > 0 };

    private async Task<ApiResult<ActiveCommerceState>> FetchAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ApiResult<CommerceProfileDto> result = await apiClient.GetCommerceProfileAsync(cancellationToken);
        if (result.Value is not { } profile)
            return new ApiResult<ActiveCommerceState>(result.Status, null, result.Errors);

        CommerceRole? cookieRole = cookie.Read(context)?.ActiveRole;
        CommerceRole? activeRole = cookieRole is { } selected && profile.Roles.Contains(selected)
            ? selected
            : profile.DefaultRole;

        if (activeRole is { } resolved)
            context.Items[ActiveRoleItemKey] = resolved;

        return new ApiResult<ActiveCommerceState>(result.Status, new ActiveCommerceState(profile, activeRole), result.Errors);
    }
}
