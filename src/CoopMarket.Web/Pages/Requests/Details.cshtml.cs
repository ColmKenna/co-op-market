using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Requests;

/// <summary>One request, for the member who made it and the one who answers it.</summary>
[Authorize]
public sealed class DetailsModel(CoopMarketApiClient apiClient) : PageModel
{
    public RequestDto? Current { get; private set; }
    public bool ApiFailed { get; private set; }
    public bool AskForLocation { get; private set; }

    /// <summary>Whether something else happened to the request before the member's click.</summary>
    public bool WasTooLate { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<RequestDto> result = await apiClient.GetRequestAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Current = result.Value;
        if (Current is not null)
        {
            AskForLocation = await apiClient.ShouldAskForLocationAsync(Current.DistanceKm, cancellationToken);
            return Page();
        }

        ApiFailed = result.Status != HttpStatusCode.NotFound;
        Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
        return Page();
    }

    public async Task<IActionResult> OnPostAnswerAsync(Guid id, bool accept, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AnswerRequestAsync(id, accept, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostExtendAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.ExtendRequestAsync(id, cancellationToken), cancellationToken);

    private async Task<IActionResult> FinishAsync(Guid id, ApiResult<Done> result, CancellationToken cancellationToken)
    {
        if (result.Value is not null)
            return RedirectToPage(new { id });
        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        IActionResult page = await OnGetAsync(id, cancellationToken);
        WasTooLate = result.Status == HttpStatusCode.Conflict;
        ApiFailed |= result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return page;
    }
}
