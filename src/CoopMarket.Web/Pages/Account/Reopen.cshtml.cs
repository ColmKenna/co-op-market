using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>Lets a member who paused their account reopen it before permanent deletion. No <c>[NotWhileSuspended]</c> so suspended members can also reopen.</summary>
[Authorize]
public sealed class ReopenModel(CoopMarketApiClient apiClient, MemberStanding standing) : PageModel
{
    public PauseNoticeDto? Paused { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Paused = await standing.FindPauseAsync(HttpContext);
        if (Paused is null)
            return RedirectToPage("/Index");

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.ReopenAccountAsync(cancellationToken);
        if (result.Value is not null)
        {
            standing.Invalidate(User);
            TempData["StatusMessage"] = "Your account is open again.";
            return RedirectToPage("/Index");
        }

        if (result.Status == HttpStatusCode.Conflict)
        {
            standing.Invalidate(User);
            return RedirectToPage("/Index");
        }

        Paused = await standing.FindPauseAsync(HttpContext);
        ApiFailed = true;
        return Page();
    }
}
