using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Pages.Listings;

[Authorize]
[NotWhileSuspended]
[RequestSizeLimit(MaxRequestBytes)]
public sealed class EditModel(CoopMarketApiClient apiClient, TimeProvider clock) : ListingFormModel(apiClient, clock)
{
    private readonly CoopMarketApiClient _apiClient = apiClient;

    public override ListingKind OfferedKind => Existing?.Kind ?? ListingKind.Item;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is { } elsewhere)
            return elsewhere;

        if (Existing is not null)
        {
            Title = Existing.Title;
            Description = Existing.Description;
            Quantity = Existing.Quantity;
            UseBy = Existing.UseBy?.ToString("O");
            AvailabilityDescription = Existing.AvailabilityDescription;
            Place = Existing.Area;
            KeepPhotos = [.. Existing.PhotoIds];
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await _apiClient.EditListingAsync(id, Input, cancellationToken);
        if (result.Value is not null || result.Status == HttpStatusCode.NotFound)
            return RedirectToPage("/Listings/Details", new { id });

        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        ApiFailed = !ModelState.AddErrors(result);
        return await LoadAsync(id, cancellationToken) ?? Page();
    }

    /// <returns>Where to go instead, when the form can't be shown to this member.</returns>
    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<ListingDto> result = await _apiClient.GetListingAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.NotFound)
            return RedirectToPage("/Listings/Details", new { id });
        if (result.Value is { IsYours: false })
            return Forbid();

        Existing = result.Value;
        ApiFailed |= Existing is null;
        await LoadPlacesAsync(cancellationToken);
        return null;
    }
}
