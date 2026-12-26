using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>The top-chrome notifications dropdown, showing the unseen count, recent alerts and a link to all activity.</summary>
public sealed class ActivityLinkViewComponent(UnseenAlerts unseenAlerts, MemberStanding standing) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(bool isCurrent)
    {
        // An account without a public name has no profile, so nothing can happen to it.
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 })
            return Content("");

        // The notice further down needs this answer. Asking now means waiting for both at once.
        Task suspension = standing.FindSuspensionAsync(HttpContext);
        UnseenSummary summary = await unseenAlerts.GetSummaryAsync(HttpContext);
        await suspension;
        return View(new ActivityLink(summary.Count, summary.Recent, isCurrent));
    }
}

public sealed record ActivityLink(int Unseen, IReadOnlyList<AlertDto> Recent, bool IsCurrent);
