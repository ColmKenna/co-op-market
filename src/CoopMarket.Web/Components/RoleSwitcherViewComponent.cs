using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>Shows the active-role switcher in the header when the signed-in member holds two or more roles.</summary>
public sealed class RoleSwitcherViewComponent(ActiveCommerceSession commerceSession) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(bool hasForm)
    {
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 })
            return Content("");

        ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, HttpContext.RequestAborted);
        if (state is null || state.Profile.Roles.Count < 2 || state.ActiveRole is not { } activeRole)
            return Content("");

        string currentUrl = HttpContext.Request.Path + HttpContext.Request.QueryString;
        CommerceRole[] otherRoles = [.. state.Profile.Roles.Where(role => role != activeRole)];
        return View(new RoleSwitcherModel(activeRole, otherRoles, hasForm, currentUrl));
    }
}

public sealed record RoleSwitcherModel(
    CommerceRole ActiveRole,
    IReadOnlyList<CommerceRole> OtherRoles,
    bool HasForm,
    string CurrentUrl);
