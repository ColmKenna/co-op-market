using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>The menu's link to the member's activity, with how many alerts they haven't seen.</summary>
public sealed class ActivityLinkViewComponent(CoopMarketApiClient apiClient, MemberStanding standing) : ViewComponent
{
    /// <summary>Every page waits for the count, so a slow API must not hold it up for long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    public async Task<IViewComponentResult> InvokeAsync(bool isCurrent)
    {
        // An account without a public name has no profile, so nothing can happen to it.
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 })
            return Content("");

        // The notice further down needs this answer. Asking now means waiting for both at once.
        Task suspension = standing.FindSuspensionAsync(HttpContext);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        timeout.CancelAfter(Patience);
        int unseen = 0;
        try
        {
            unseen = (await apiClient.CountUnseenAlertsAsync(timeout.Token)).Value?.Count ?? 0;
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // The link still works without the count.
        }

        await suspension;
        return View(new ActivityLink(unseen, isCurrent));
    }
}

public sealed record ActivityLink(int Unseen, bool IsCurrent);
