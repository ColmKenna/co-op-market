using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>Role-specific left operational navigation rail. Renders only once at least one page exists for the role.</summary>
public sealed class RoleRailViewComponent(ActiveCommerceSession commerceSession) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(string? currentPage)
    {
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 })
            return Content("");

        ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, HttpContext.RequestAborted);
        IReadOnlyList<RoleNavItem> items = RoleNavigation.VisibleEntriesFor(state?.ActiveRole);
        if (items.Count == 0)
            return Content("");

        return View(new RoleRailModel(RoleNavigation.RoleLabel(state?.ActiveRole), items, currentPage));
    }
}

public sealed record RoleRailModel(string RoleLabel, IReadOnlyList<RoleNavItem> Items, string? CurrentPage);
