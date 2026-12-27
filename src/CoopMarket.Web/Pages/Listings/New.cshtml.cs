using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Pages.Listings;

[Authorize]
[NotWhileSuspended]
[RequestSizeLimit(MaxRequestBytes)]
public sealed class NewModel(CoopMarketApiClient apiClient, TimeProvider clock) : ListingFormModel(apiClient, clock)
{
    private readonly CoopMarketApiClient _apiClient = apiClient;

    /// <summary>Made with the form, so that sending it twice publishes one listing.</summary>
    [BindProperty] public Guid Id { get; set; }

    [BindProperty(SupportsGet = true)] public ListingKind Kind { get; set; }

    public override ListingKind OfferedKind => Kind == ListingKind.Produce ? ListingKind.Produce : ListingKind.Item;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile to lend from.
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        Id = Guid.NewGuid();
        Place = (await _apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value?.Area;
        await LoadPlacesAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await _apiClient.PublishListingAsync(Id, OfferedKind, Input, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage("/Listings/Details", new { id = Id });
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Index");

        ApiFailed = !ModelState.AddErrors(result);
        await LoadPlacesAsync(cancellationToken);
        return Page();
    }
}
