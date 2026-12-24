using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Verifications;

/// <summary>Evidence that waits for a decision, for administrators. The API refuses anyone else.</summary>
[Authorize]
public sealed class IndexModel(CoopMarketApiClient apiClient) : PageModel
{
    private const int LastPage = 1000;

    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public VerificationQueueDto? Queue { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Clamp(PageNumber, 1, LastPage);
        ApiResult<VerificationQueueDto> result = await apiClient.GetVerificationsAsync(PageNumber, cancellationToken);
        Queue = result.Value;
        return result.Status == HttpStatusCode.Forbidden ? RedirectToPage("/Account/AccessDenied") : Page();
    }

    public static string Describe(VerificationKind kind, bool isNewAddress) =>
        kind == VerificationKind.Identity ? "Identity" : isNewAddress ? "New address" : "Address, first check";
}
