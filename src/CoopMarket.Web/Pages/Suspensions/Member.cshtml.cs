using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Suspensions;

/// <summary>Every suspension of one member, for administrators to start or end one.</summary>
[Authorize]
public sealed class MemberModel(CoopMarketApiClient apiClient, MemberStanding standing) : PageModel
{
    [BindProperty(SupportsGet = true)] public Guid Id { get; set; }

    /// <summary>The report that led here, or null.</summary>
    [BindProperty(SupportsGet = true)] public Guid? Case { get; set; }

    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? PrivateNote { get; set; }

    /// <summary>Made with the form, so that sending it twice makes one suspension.</summary>
    public Guid NextId { get; } = Guid.NewGuid();

    public SuspensionHistoryDto? History { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether another administrator acted before the click.</summary>
    public bool WasTooLate { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiResult<SuspensionHistoryDto> result = await apiClient.GetSuspensionHistoryAsync(Id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        History = result.Value;
        if (History is null)
        {
            ApiFailed = result.Status != HttpStatusCode.NotFound;
            Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostSuspendAsync(Guid suspension, CancellationToken cancellationToken) =>
        await FinishAsync(
            await apiClient.SuspendAsync(suspension, Id, Reason, PrivateNote, Case, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostReinstateAsync(Guid suspension, CancellationToken cancellationToken) =>
        await FinishAsync(await apiClient.ReinstateAsync(suspension, cancellationToken), cancellationToken);

    private async Task<IActionResult> FinishAsync(ApiResult<Done> result, CancellationToken cancellationToken)
    {
        if (result.Value is not null)
        {
            standing.InvalidateAll();
            return RedirectToPage(new { Id });
        }

        if (result.Status == HttpStatusCode.Conflict)
            standing.InvalidateAll();

        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        ModelState.Clear();
        IActionResult page = await OnGetAsync(cancellationToken);
        WasTooLate = result.Status == HttpStatusCode.Conflict;
        ApiFailed |= !ModelState.AddErrors(result) && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return page;
    }
}
