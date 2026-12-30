using CoopMarket.Web.Pages.Shared;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Listings;

/// <summary>What the forms for a new listing and an existing one have in common.</summary>
public abstract class ListingFormModel(CoopMarketApiClient apiClient, TimeProvider clock) : PageModel
{
    // Five photos of 10 MB, and the text.
    protected const long MaxRequestBytes = 51 * 1024 * 1024;

    private readonly DateOnly _today = IrishTime.Today(clock);

    [BindProperty] public string? Title { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Quantity { get; set; }
    [BindProperty] public string? UseBy { get; set; }
    [BindProperty] public string? AvailabilityDescription { get; set; }
    [BindProperty] public string? Place { get; set; }
    [BindProperty] public List<IFormFile> Photos { get; set; } = [];

    /// <summary>The photos to keep, of those that the listing already has.</summary>
    [BindProperty] public List<Guid> KeepPhotos { get; set; } = [];

    /// <summary>The listing's photos, or none when it is new.</summary>
    public ListingDto? Existing { get; protected set; }

    public abstract ListingKind OfferedKind { get; }
    public bool OffersHelp => OfferedKind == ListingKind.TimeOrSkills;
    public IReadOnlyList<string> Places { get; private set; } = [];
    public bool ApiFailed { get; protected set; }

    /// <summary>The produce expiry date field with Irish calendar bounds and instructions.</summary>
    public DateRangeField UseByField => DateRangeField.WithinOneYear(
        id: "useBy",
        name: "useBy",
        label: "Use by",
        validationKey: nameof(UseBy),
        value: UseBy,
        today: _today,
        contextHint: "The last day it will be good. People can't find it after that.");

    protected ListingInput Input => new(Title, Description, Quantity, UseBy, Place, Photos, KeepPhotos, AvailabilityDescription);

    protected async Task LoadPlacesAsync(CancellationToken cancellationToken)
    {
        string[]? places = (await apiClient.GetPlacesAsync(cancellationToken)).Value;
        ApiFailed |= places is null;
        Places = places ?? [];
    }
}
