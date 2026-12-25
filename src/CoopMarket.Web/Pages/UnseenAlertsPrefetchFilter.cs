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
        if ((HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) &&
            !string.Equals(context.ActionDescriptor.ViewEnginePath, "/Activity", StringComparison.OrdinalIgnoreCase) &&
            context.HttpContext.User.Identity?.IsAuthenticated == true &&
            context.HttpContext.User.FindFirstValue("nickname") is { Length: > 0 })
            context.HttpContext.RequestServices.GetRequiredService<UnseenAlerts>().Prefetch(context.HttpContext);

        await next();
    }
}
