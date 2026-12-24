using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Verifications;

/// <summary>One member's evidence, and the administrator's decision.</summary>
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DetailsModel(CoopMarketApiClient apiClient) : PageModel
{
    public VerificationDto? Verification { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether it stopped waiting before the administrator's click.</summary>
    public bool WasTooLate { get; private set; }

    [BindProperty] public string? Reason { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<VerificationDto> result = await apiClient.GetVerificationAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Verification = result.Value;
        if (Verification is null)
        {
            ApiFailed = result.Status != HttpStatusCode.NotFound;
            Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
        }

        return Page();
    }

    public Task<IActionResult> OnPostApproveAsync(Guid id, CancellationToken cancellationToken) =>
        DecideAsync(id, isApproved: true, cancellationToken);

    public Task<IActionResult> OnPostRejectAsync(Guid id, CancellationToken cancellationToken) =>
        DecideAsync(id, isApproved: false, cancellationToken);

    private async Task<IActionResult> DecideAsync(Guid id, bool isApproved, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.DecideVerificationAsync(id, isApproved, Reason, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage(new { id });
        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        ModelState.Clear();
        IActionResult page = await OnGetAsync(id, cancellationToken);
        WasTooLate = result.Status == HttpStatusCode.Conflict;
        ApiFailed |= !ModelState.AddErrors(result) && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return page;
    }
}
