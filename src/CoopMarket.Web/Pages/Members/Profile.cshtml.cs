using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Members;

[Authorize]
public sealed class ProfileModel(
    CoopMarketApiClient apiClient,
    ActiveCommerceSession commerceSession,
    IConfiguration configuration) : PageModel
{
    public string? ManageAccountUrl { get; private set; }
    public MemberDto? Member { get; private set; }
    public IReadOnlyList<ListingSummaryDto> Listings { get; private set; } = [];
    public bool HasMoreListings { get; private set; }
    public bool ApiFailed { get; private set; }
    public bool AskForLocation { get; private set; }
    public bool ListingsFailed { get; private set; }

    /// <summary>What other members wrote about this one, or null when that couldn't be read.</summary>
    public ReviewsDto? Reviews { get; private set; }

    /// <summary>What became of the evidence they sent, on their own profile. Null when that couldn't be read.</summary>
    public OwnVerificationDto? OwnVerification { get; private set; }

    /// <summary>Their marketplace roles and business profile status, on their own profile.</summary>
    public CommerceProfileDto? Commerce { get; private set; }

    /// <summary>Their active marketplace role, on their own profile.</summary>
    public CommerceRole? ActiveRole { get; private set; }

    /// <summary>Whether they tried to vouch for someone without being verified.</summary>
    public bool CannotVouch { get; private set; }

    /// <summary>Whether what the member clicked couldn't be saved.</summary>
    public bool ChangeFailed { get; private set; }

    [BindProperty(SupportsGet = true)] public int ListingsPage { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<MemberDto> result = await apiClient.GetMemberAsync(id, cancellationToken);
        Member = result.Value;
        if (Member is not null)
        {
            if (Member.IsYou)
                ManageAccountUrl = AccountServerLinks.ManageAccountUrl(configuration, $"/members/{id}");
            ListingsPage = PageNumberClamp.Clamp(ListingsPage);
            PageNumber = PageNumberClamp.Clamp(PageNumber);
            Task<ApiResult<MemberListingsDto>> listingsTask = apiClient.GetListingsAsync(id, ListingsPage, cancellationToken);
            Task<ApiResult<ReviewsDto>> reviewsTask = apiClient.GetReviewsAsync(id, PageNumber, cancellationToken);
            Task<ApiResult<OwnVerificationDto>>? ownVerificationTask = Member.IsYou
                ? apiClient.GetOwnVerificationAsync(cancellationToken)
                : null;
            Task<ActiveCommerceState?>? commerceTask = Member.IsYou
                ? commerceSession.GetAsync(HttpContext, cancellationToken)
                : null;
            Task<bool> askForLocationTask = Member.IsYou
                ? Task.FromResult(false)
                : apiClient.ShouldAskForLocationAsync(Member.DistanceKm, cancellationToken);

            await Task.WhenAll(
                listingsTask,
                reviewsTask,
                ownVerificationTask ?? Task.CompletedTask,
                commerceTask ?? Task.CompletedTask,
                askForLocationTask);

            MemberListingsDto? listings = (await listingsTask).Value;
            ListingsFailed = listings is null;
            Listings = listings?.Listings ?? [];
            HasMoreListings = listings?.HasMore == true;
            Reviews = (await reviewsTask).Value;
            OwnVerification = ownVerificationTask is not null ? (await ownVerificationTask).Value : null;
            ActiveCommerceState? commerceState = commerceTask is not null ? await commerceTask : null;
            Commerce = commerceState?.Profile;
            ActiveRole = commerceState?.ActiveRole;
            AskForLocation = await askForLocationTask;
            return;
        }

        ApiFailed = result.Status != HttpStatusCode.NotFound;
        Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
    }

    public async Task<IActionResult> OnPostVouchAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.VouchAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawVouchAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.WithdrawVouchAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostBlockAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.BlockAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostUnblockAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.UnblockAsync(id, cancellationToken), cancellationToken);

    private async Task<IActionResult> FinishAsync(Guid id, ApiResult<Done> result, CancellationToken cancellationToken)
    {
        if (result.Value is not null)
            return RedirectToPage(new { id });
        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        await OnGetAsync(id, cancellationToken);
        CannotVouch = result.Status == HttpStatusCode.Conflict;
        ChangeFailed = Member is not null && !CannotVouch;
        return Page();
    }
}
