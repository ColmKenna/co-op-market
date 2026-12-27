using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoopMarket.Web.Pages;

/// <summary>
///     Starts fetching unseen alert counts alongside Razor Page handlers so layout rendering does not wait serially.
///     Runs after <see cref="NotWhileSuspendedAttribute" /> so redirected suspended members do not trigger unused calls.
/// </summary>
internal sealed class UnseenAlertsPrefetchFilter : IAsyncPageFilter, IOrderedFilter
{
    public int Order => 1000;

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        string method = context.HttpContext.Request.Method;
        string path = context.ActionDescriptor.ViewEnginePath;
        bool isActivity = string.Equals(path, "/Activity", StringComparison.OrdinalIgnoreCase);
        ActiveCommerceSession? commerceSession = null;

        if ((HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) &&
            context.HttpContext.User.Identity?.IsAuthenticated == true &&
            context.HttpContext.User.FindFirstValue("nickname") is { Length: > 0 })
        {
            if (!isActivity)
                context.HttpContext.RequestServices.GetRequiredService<UnseenAlerts>().Prefetch(context.HttpContext);

            // On /Index and /Commerce/Roles, EnsureOwnProfileAsync runs in the handler first.
            if (!string.Equals(path, "/Index", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(path, "/Commerce/Roles", StringComparison.OrdinalIgnoreCase))
            {
                commerceSession = context.HttpContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
                commerceSession.Prefetch(context.HttpContext);
            }

            if (!isActivity &&
                !string.Equals(path, "/Account/Delete", StringComparison.OrdinalIgnoreCase) &&
                context.HttpContext.RequestServices.GetRequiredService<MemberStanding>()
                    .IsKnownSuspended(context.HttpContext))
            {
                context.HttpContext.RequestServices.GetRequiredService<MemberRequests>()
                    .Prefetch(context.HttpContext.RequestAborted);
            }
        }

        await next();

        if (isActivity && commerceSession is not null)
            await commerceSession.WaitIfPrefetchedAsync(context.HttpContext);
    }
}
