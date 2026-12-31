using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Listings;

[AllowAnonymous]
public sealed class DetailsModel(CoopMarketApiClient apiClient, MemberStanding standing, IConfiguration configuration) : PageModel
{
    /// <summary>Matches the sign-in server's setting, so the button never leads to a page that is turned off.</summary>
    public bool AllowRegistration { get; } = configuration.GetValue<bool>("Accounts:AllowRegistration");

    /// <summary>The search that led here, for the way back to it.</summary>
    [BindProperty(SupportsGet = true)] public string? Place { get; set; }

    [BindProperty(SupportsGet = true)] public int? Radius { get; set; }
    [BindProperty(SupportsGet = true)] public ListingKind? Kind { get; set; }
    [BindProperty(SupportsGet = true)] public bool AvailableOnly { get; set; }
    [BindProperty(SupportsGet = true)] public int? PageNumber { get; set; }

    /// <summary>This page, with the search that led here.</summary>
    public string Address => Request.Path + Request.QueryString;

    public ListingDto? Listing { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>The member's latest request for this listing that is open or accepted.</summary>
    public RequestSummaryDto? OwnRequest { get; private set; }

    /// <summary>Whether to offer a signed-in member the form. Visitors are asked to join first.</summary>
    public bool CanAsk { get; private set; }

    /// <summary>What the member has borrowed, when that matters because they would like to ask.</summary>
    public IReadOnlyList<LoanDto> Loans { get; private set; } = [];

    /// <summary>Whether the member is suspended, and so can only delete a listing of theirs.</summary>
    public bool IsSuspended { get; private set; }

    public bool AskForLocation { get; private set; }

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<ListingDto> result = await apiClient.GetListingAsync(id, cancellationToken);
        Listing = result.Value;
        if (Listing is null)
        {
            ApiFailed = this.SetMissingStatus(result.Status);
            return;
        }

        Task<SuspensionNoticeDto?> suspensionTask = standing.FindSuspensionAsync(HttpContext);
        // An account without a public name has no profile to ask from.
        if (User.HasDisplayName() && !Listing.IsYours)
        {
            if (Listing.Kind != ListingKind.TimeOrSkills)
            {
                await LoadViewerEligibilityAsync(id, Listing, suspensionTask, cancellationToken);
                return;
            }

            AskForLocation = await apiClient.ShouldAskForLocationAsync(Listing.DistanceKm, cancellationToken);
        }

        IsSuspended = await suspensionTask is not null;
    }

    private async Task LoadViewerEligibilityAsync(
        Guid id, ListingDto listing, Task<SuspensionNoticeDto?> suspensionTask, CancellationToken cancellationToken)
    {
        Task<ApiResult<RequestSummaryDto[]>> requestsTask = apiClient.GetRequestsAsync(id, cancellationToken);
        Task<ApiResult<LoanDto[]>>? loansTask = listing is { IsAvailable: true, HasExpired: false }
            ? apiClient.GetLoansAsync(cancellationToken)
            : null;
        Task<bool> askForLocationTask = apiClient.ShouldAskForLocationAsync(listing.DistanceKm, cancellationToken);

        await Task.WhenAll(
            suspensionTask,
            requestsTask,
            loansTask ?? Task.CompletedTask,
            askForLocationTask);

        IsSuspended = await suspensionTask is not null;
        RequestSummaryDto[]? requests = (await requestsTask).Value;
        ApiFailed = requests is null;
        OwnRequest = requests?.FirstOrDefault(request =>
            request is { IsYours: true, ExchangeStatus: not (ExchangeStatus.Completed or ExchangeStatus.NotReturned) });
        CanAsk = !IsSuspended && requests is not null && OwnRequest?.Status != RequestStatus.Open && listing is { IsAvailable: true, HasExpired: false };
        if (CanAsk && loansTask is not null)
            await EvaluateOverdueLoansAsync(loansTask);

        AskForLocation = await askForLocationTask;
    }

    private async Task EvaluateOverdueLoansAsync(Task<ApiResult<LoanDto[]>> loansTask)
    {
        LoanDto[]? loans = (await loansTask).Value;
        ApiFailed |= loans is null;
        Loans = loans ?? [];
        CanAsk = !Loans.Any(loan => loan.IsOverdue);
    }

    public async Task<IActionResult> OnPostAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.SetAvailabilityAsync(id, isAvailable, cancellationToken),
            RedirectToPage(new { id }), cancellationToken);

    public async Task<IActionResult> OnPostInterestAsync(Guid id, bool register, CancellationToken cancellationToken) =>
        await FinishAsync(
            id,
            register
                ? await apiClient.RegisterInterestAsync(id, cancellationToken)
                : await apiClient.WithdrawInterestAsync(id, cancellationToken),
            RedirectToPage(new { id }), cancellationToken);

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.DeleteListingAsync(id, cancellationToken), RedirectToPage("/Index"), cancellationToken);

    private Task<IActionResult> FinishAsync(
        Guid id, ApiResult<Done> result, IActionResult next, CancellationToken cancellationToken) =>
        this.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => next,
                ReloadAsync = async () =>
                {
                    await OnGetAsync(id, cancellationToken);
                    return Page();
                },
                // After a conflict, the page shows that the listing is promised to someone or on loan.
                OnFailure = (_, apiFailed) => ApiFailed |= apiFailed,
                AddValidationErrors = false
            });
}
