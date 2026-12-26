using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoopMarket.Web.Pages;

/// <summary>
///     Restricts a Razor Page to specific active marketplace roles. Runs after <see cref="NotWhileSuspendedAttribute" />
///     (Order 0) and before <see cref="UnseenAlertsPrefetchFilter" /> (Order 1000). Refusals return <see cref="ForbidResult" />
///     so they are recorded in <c>security.RefusedRequests</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequireCommerceRoleAttribute(params CommerceRole[] allowedRoles) : Attribute, IAsyncPageFilter, IOrderedFilter
{
    public int Order => 500;

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        ActiveCommerceSession commerceSession = context.HttpContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
        ApiResult<ActiveCommerceState> result = await commerceSession.GetResultAsync(
            context.HttpContext, context.HttpContext.RequestAborted);

        if (result.Value is null)
        {
            if (result.Status == HttpStatusCode.Forbidden)
                context.Result = new ForbidResult();
            else
                await next();
            return;
        }

        if (result.Value.ActiveRole is not { } activeRole || !allowedRoles.Contains(activeRole))
        {
            context.Result = new ForbidResult();
            return;
        }

        await next();
    }
}
