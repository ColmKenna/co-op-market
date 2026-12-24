using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Suspensions;

/// <summary>Whom moderators would like suspended and who is, for administrators. The API refuses anyone else.</summary>
[Authorize]
public sealed class IndexModel(CoopMarketApiClient apiClient) : PageModel
{
    private const int LastPage = 1000;

    /// <summary>The page of cases that wait.</summary>
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    /// <summary>The page of suspended members.</summary>
    [BindProperty(SupportsGet = true)] public int SuspendedPage { get; set; } = 1;

    public QueueDto? Escalations { get; private set; }
    public RunningSuspensionsDto? Suspended { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Clamp(PageNumber, 1, LastPage);
        SuspendedPage = Math.Clamp(SuspendedPage, 1, LastPage);
        ApiResult<QueueDto> result = await apiClient.GetEscalationsAsync(PageNumber, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Escalations = result.Value;
        Suspended = (await apiClient.GetSuspensionsAsync(SuspendedPage, cancellationToken)).Value;
        return Page();
    }
}
