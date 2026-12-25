using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Members;

[Authorize]
public sealed class ProfileModel(CoopMarketApiClient apiClient) : PageModel
{
    private const int LastPage = 1000;

    public MemberDto? Member { get; private set; }
    public IReadOnlyList<ListingSummaryDto> Listings { get; private set; } = [];
    public bool ApiFailed { get; private set; }
    public bool AskForLocation { get; private set; }
    public bool ListingsFailed { get; private set; }

    /// <summary>What other members wrote about this one, or null when that couldn't be read.</summary>
    public ReviewsDto? Reviews { get; private set; }

    /// <summary>What became of the evidence they sent, on their own profile. Null when that couldn't be read.</summary>
    public OwnVerificationDto? OwnVerification { get; private set; }

    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<MemberDto> result = await apiClient.GetMemberAsync(id, cancellationToken);
        Member = result.Value;
        if (Member is not null)
        {
            PageNumber = Math.Clamp(PageNumber, 1, LastPage);
            Task<ApiResult<ListingSummaryDto[]>> listingsTask = apiClient.GetListingsAsync(id, cancellationToken);
            Task<ApiResult<ReviewsDto>> reviewsTask = apiClient.GetReviewsAsync(id, PageNumber, cancellationToken);
            Task<ApiResult<OwnVerificationDto>>? ownVerificationTask = Member.IsYou
                ? apiClient.GetOwnVerificationAsync(cancellationToken)
                : null;
            Task<bool> askForLocationTask = Member.IsYou
                ? Task.FromResult(false)
                : apiClient.ShouldAskForLocationAsync(Member.DistanceKm, cancellationToken);

            await Task.WhenAll(
                listingsTask,
                reviewsTask,
                ownVerificationTask ?? Task.CompletedTask,
                askForLocationTask);

            ListingSummaryDto[]? listings = (await listingsTask).Value;
            ListingsFailed = listings is null;
            Listings = listings ?? [];
            Reviews = (await reviewsTask).Value;
            OwnVerification = ownVerificationTask is not null ? (await ownVerificationTask).Value : null;
            AskForLocation = await askForLocationTask;
            return;
        }

        ApiFailed = result.Status != HttpStatusCode.NotFound;
        Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
    }
}
