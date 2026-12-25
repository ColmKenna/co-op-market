using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>The menu's link to the member's activity, with how many alerts they haven't seen.</summary>
public sealed class ActivityLinkViewComponent(UnseenAlerts unseenAlerts, MemberStanding standing) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(bool isCurrent)
    {
        // An account without a public name has no profile, so nothing can happen to it.
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 })
            return Content("");

        // The notice further down needs this answer. Asking now means waiting for both at once.
        Task suspension = standing.FindSuspensionAsync(HttpContext);
        int unseen = await unseenAlerts.GetCountAsync(HttpContext);
        await suspension;
        return View(new ActivityLink(unseen, isCurrent));
    }
}

public sealed record ActivityLink(int Unseen, bool IsCurrent);
