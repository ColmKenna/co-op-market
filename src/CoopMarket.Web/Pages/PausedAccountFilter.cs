using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoopMarket.Web.Pages;

/// <summary>Redirects a signed-in member with a paused account to <c>/Account/Reopen</c> before other page filters run.</summary>
internal sealed class PausedAccountFilter : IAsyncPageFilter, IOrderedFilter
{
    private static readonly HashSet<string> ExemptPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Account/Reopen",
        "/Account/Delete",
        "/Account/Deleted",
        "/Account/Paused",
        "/Account/Logout",
        "/Account/Login",
        "/Account/AccessDenied",
        "/Error"
    };

    public int Order => -100;

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        string viewPath = context.ActionDescriptor.ViewEnginePath;
        if (HttpMethods.IsGet(context.HttpContext.Request.Method)
            && context.HttpContext.User.Identity?.IsAuthenticated == true
            && context.HttpContext.User.FindFirstValue("nickname") is { Length: > 0 }
            && !ExemptPages.Contains(viewPath)
            && await context.HttpContext.RequestServices.GetRequiredService<MemberStanding>()
                .FindPauseAsync(context.HttpContext) is not null)
        {
            context.Result = new RedirectToPageResult("/Account/Reopen");
            return;
        }

        await next();
    }
}
