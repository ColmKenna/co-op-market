using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoopMarket.Web.Pages;

/// <summary>
///     Starts fetching unseen alert counts alongside Razor Page handlers so layout rendering does not wait serially.
///     Runs after <see cref="NotWhileSuspendedAttribute" /> so redirected suspended members do not trigger unused calls.
/// </summary>
internal sealed class UnseenAlertsPrefetchFilter : IAsyncPageFilter, IOrderedFilter
{
    private const string ActivityPath = "/Activity";
    private const string IndexPath = "/Index";
    private const string CommerceRolesPath = "/Commerce/Roles";
    private const string AccountDeletePath = "/Account/Delete";

    public int Order => 1000;

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (!CanPrefetch(context.HttpContext))
        {
            await next();
            return;
        }
        string path = context.ActionDescriptor.ViewEnginePath;
        PrefetchUnseenAlerts(context.HttpContext, path);
        ActiveCommerceSession? commerceSession = TryPrefetchCommerce(context.HttpContext, path);
        PrefetchSuspendedMemberRequests(context.HttpContext, path);
        await next();
        if (IsActivityPath(path) && commerceSession is not null)
            await commerceSession.WaitIfPrefetchedAsync(context.HttpContext);
    }

    private static bool CanPrefetch(HttpContext httpContext)
    {
        string method = httpContext.Request.Method;
        return (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) &&
               httpContext.User.Identity?.IsAuthenticated == true &&
               httpContext.User.HasDisplayName();
    }

    private static void PrefetchUnseenAlerts(HttpContext httpContext, string path)
    {
        if (!IsActivityPath(path))
            httpContext.RequestServices.GetRequiredService<UnseenAlerts>().Prefetch(httpContext);
    }

    private static ActiveCommerceSession? TryPrefetchCommerce(HttpContext httpContext, string path)
    {
        bool isProfileBootstrapPage =
            string.Equals(path, IndexPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, CommerceRolesPath, StringComparison.OrdinalIgnoreCase);

        // On /Index and /Commerce/Roles, wait for EnsureOwnProfileAsync only when the profile cache is cold.
        OwnProfileCache? profileCache = httpContext.RequestServices.GetService<OwnProfileCache>();
        if (isProfileBootstrapPage && (profileCache is null || !profileCache.HasCachedProfile(httpContext.User)))
            return null;

        ActiveCommerceSession commerceSession = httpContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
        commerceSession.Prefetch(httpContext);
        if (!string.Equals(path, "/Cart", StringComparison.OrdinalIgnoreCase) &&
            httpContext.RequestServices.GetService<CartCount>() is { } count)
            count.Prefetch(httpContext.RequestServices.GetRequiredService<CoopMarketApiClient>());
        return commerceSession;
    }

    private static void PrefetchSuspendedMemberRequests(HttpContext httpContext, string path)
    {
        if (!IsActivityPath(path) &&
            !string.Equals(path, AccountDeletePath, StringComparison.OrdinalIgnoreCase) &&
            httpContext.RequestServices.GetRequiredService<MemberStanding>().IsKnownSuspended(httpContext))
        {
            httpContext.RequestServices.GetRequiredService<MemberRequests>().Prefetch(httpContext.RequestAborted);
        }
    }

    private static bool IsActivityPath(string path) =>
        string.Equals(path, ActivityPath, StringComparison.OrdinalIgnoreCase);
}
