using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoopMarket.Web.Pages;

/// <summary>Shows a suspended member why they are suspended, in place of a form that the API would refuse.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class NotWhileSuspendedAttribute : Attribute, IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (HttpMethods.IsGet(context.HttpContext.Request.Method) &&
            await context.HttpContext.RequestServices.GetRequiredService<MemberStanding>()
                .FindSuspensionAsync(context.HttpContext) is not null)
            context.Result = new RedirectToPageResult("/Suspension");
        else
            await next();
    }
}
