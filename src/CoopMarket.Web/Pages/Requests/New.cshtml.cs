using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Requests;

[Authorize]
[NotWhileSuspended]
public sealed class NewModel(CoopMarketApiClient apiClient) : PageModel
{
    /// <summary>How long a request can wait for an answer.</summary>
    public static readonly IReadOnlyList<(int Days, string Name)> Waits =
        [(1, "1 day"), (3, "3 days"), (7, "1 week"), (14, "2 weeks"), (28, "4 weeks")];

    /// <summary>Made with the form, so that sending it twice makes one request.</summary>
    [BindProperty] public Guid Id { get; set; }

    [BindProperty] public string? Purpose { get; set; }
    [BindProperty] public string? Timing { get; set; }
    [BindProperty] public int DaysOpen { get; set; } = 7;

    /// <summary>The listing's ID.</summary>
    [BindProperty(SupportsGet = true, Name = "listing")] public Guid ListingId { get; set; }

    public ListingDto? Listing { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>What the member has borrowed. Anything overdue has to go back before they can ask for more.</summary>
    public IReadOnlyList<LoanDto> Loans { get; private set; } = [];

    public bool HasOverdue => Loans.Any(loan => loan.IsOverdue);

    /// <summary>Whether the member can still ask for the listing.</summary>
    public bool IsAvailable => Listing is { Kind: not ListingKind.TimeOrSkills, IsAvailable: true, HasExpired: false };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile to ask from.
        if (!User.TryGetDisplayName(out string displayName))
            return RedirectToPage("/Index");

        Id = Guid.NewGuid();
        await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        await LoadAsync(cancellationToken);
        return Listing is { IsYours: true } or { Kind: ListingKind.TimeOrSkills }
            ? RedirectToPage("/Listings/Details", new { id = ListingId })
            : Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<Done> result =
            await apiClient.SendRequestAsync(Id, ListingId, Purpose, Timing, DaysOpen, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage("/Requests/Details", new { id = Id });
        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        await LoadAsync(cancellationToken);
        // The listing's own page shows the request that the member already has.
        if (result.Status == HttpStatusCode.Conflict && IsAvailable && !HasOverdue)
            return RedirectToPage("/Listings/Details", new { id = ListingId });

        ApiFailed |= !ModelState.AddErrors(result) && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return Page();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Task<ApiResult<ListingDto>> listingTask = apiClient.GetListingAsync(ListingId, cancellationToken);
        Task<ApiResult<LoanDto[]>> loansTask = apiClient.GetLoansAsync(cancellationToken);

        await Task.WhenAll(listingTask, loansTask);

        ApiResult<ListingDto> result = await listingTask;
        Listing = result.Value;
        LoanDto[]? loans = (await loansTask).Value;
        Loans = loans ?? [];
        ApiFailed = (Listing is null && result.Status != HttpStatusCode.NotFound) || loans is null;
    }
}
