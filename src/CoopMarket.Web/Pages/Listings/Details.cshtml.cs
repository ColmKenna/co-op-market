using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Listings;

[AllowAnonymous]
public sealed class DetailsModel(CoopMarketApiClient apiClient) : PageModel
{
    public ListingDto? Listing { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<ListingDto> result = await apiClient.GetListingAsync(id, cancellationToken);
        Listing = result.Value;
        if (Listing is not null)
            return;

        ApiFailed = result.Status != HttpStatusCode.NotFound;
        Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
    }

    public async Task<IActionResult> OnPostAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.SetAvailabilityAsync(id, isAvailable, cancellationToken),
            RedirectToPage(new { id }), cancellationToken);

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.DeleteListingAsync(id, cancellationToken), RedirectToPage("/Index"), cancellationToken);

    private async Task<IActionResult> FinishAsync(
        Guid id, ApiResult<Done> result, IActionResult next, CancellationToken cancellationToken)
    {
        if (result.Value is not null)
            return next;

        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        await OnGetAsync(id, cancellationToken);
        ApiFailed |= result.Status != HttpStatusCode.NotFound;
        return Page();
    }
}
