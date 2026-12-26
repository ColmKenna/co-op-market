using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>Global top-chrome search bar whose placeholder adapts to the member's active role.</summary>
public sealed class HeaderSearchViewComponent(ActiveCommerceSession commerceSession) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 })
            return Content("");

        ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, HttpContext.RequestAborted);
        return View(model: RoleNavigation.SearchPlaceholderFor(state?.ActiveRole));
    }
}
