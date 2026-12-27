using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Listings;

/// <summary>Shows what is offered around a place. The whole search is in the address, so it survives signing in.</summary>
[AllowAnonymous]
public sealed class IndexModel(CoopMarketApiClient apiClient) : PageModel
{
    private const int DefaultRadius = 25;

    /// <summary>The last one covers the whole island.</summary>
    public static readonly IReadOnlyList<int> Radii = [10, DefaultRadius, 50, 100, 500];

    [BindProperty(SupportsGet = true)] public string? Place { get; set; }
    [BindProperty(SupportsGet = true)] public int Radius { get; set; } = DefaultRadius;

    /// <summary>What to look for, or null for everything.</summary>
    [BindProperty(SupportsGet = true)] public ListingKind? Kind { get; set; }

    /// <summary>Whether to leave out items on loan.</summary>
    [BindProperty(SupportsGet = true)] public bool AvailableOnly { get; set; }

    // "page" is taken: Razor Pages uses it for the page's own name.
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public IReadOnlyList<string> Places { get; private set; } = [];
    public NearbyDto? Found { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>The next distance to try, or 0 when the search already covers everything.</summary>
    public int WiderRadius => Radii.FirstOrDefault(radius => radius > Radius);

    public static string Describe(int radius) => radius == Radii[^1] ? "Anywhere" : $"Within {radius} km";

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ClampQueryParameters();

        // Members start from their own area. An account without a public name has no profile, so it has no area.
        bool asked = Request.Query.ContainsKey(nameof(Place));
        if (!asked && User.TryGetDisplayName(out string displayName))
            Place = (await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value?.Area;

        if (asked || Place is not null)
        {
            IActionResult? redirect = await LoadNearbyListingsAsync(cancellationToken);
            if (redirect is not null)
                return redirect;
        }

        string[]? places = (await apiClient.GetPlacesAsync(cancellationToken)).Value;
        ApiFailed |= places is null;
        Places = places ?? [];
        return Page();
    }

    private void ClampQueryParameters()
    {
        if (!Radii.Contains(Radius))
            Radius = DefaultRadius;
        if (Kind is { } kind && !Enum.IsDefined(kind))
            Kind = null;
        PageNumber = Math.Max(PageNumber, 1);
    }

    private async Task<IActionResult?> LoadNearbyListingsAsync(CancellationToken cancellationToken)
    {
        ApiResult<NearbyDto> result = await apiClient.GetNearbyAsync(Place ?? "", Radius, Kind, AvailableOnly, PageNumber, cancellationToken);
        Found = result.Value;
        Place = Found?.Place ?? Place;
        if (Found is { Listings.Count: 0 } && PageNumber > 1)
            return RedirectToPage(new { Place, Radius, Kind, AvailableOnly, PageNumber = 1 });

        ApiFailed = Found is null && !ModelState.AddErrors(result);
        return null;
    }
}
