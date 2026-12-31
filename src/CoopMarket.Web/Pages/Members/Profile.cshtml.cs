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
    public IReadOnlyList<ProjectSummaryDto> Projects { get; private set; } = [];
    public bool HasMoreProjects { get; private set; }
    public bool ApiFailed { get; private set; }
    public bool AskForLocation { get; private set; }
    public bool ListingsFailed { get; private set; }
    public bool ProjectsFailed { get; private set; }

    /// <summary>What other members wrote about this one, or null when that couldn't be read.</summary>
    public ReviewsDto? Reviews { get; private set; }

    /// <summary>What sellers think of them as a buyer, or null when that couldn't be read.</summary>
    public RatingPageDto? BuyerRatings { get; private set; }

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
    [BindProperty(SupportsGet = true)] public int ProjectsPage { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public int RatingsPage { get; set; } = 1;

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<MemberDto> result = await apiClient.GetMemberAsync(id, cancellationToken);
        Member = result.Value;
        if (Member is null)
        {
            ApiFailed = this.SetMissingStatus(result.Status);
            return;
        }

        await LoadMemberDetailsAsync(id, Member, cancellationToken);
    }

    private async Task LoadMemberDetailsAsync(Guid id, MemberDto member, CancellationToken cancellationToken)
    {
        ListingsPage = PageNumberClamp.Clamp(ListingsPage);
        ProjectsPage = PageNumberClamp.Clamp(ProjectsPage);
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        RatingsPage = PageNumberClamp.Clamp(RatingsPage);

        Task<ApiResult<MemberListingsDto>> listingsTask = apiClient.GetListingsAsync(id, ListingsPage, cancellationToken);
        Task<ApiResult<MemberProjectsDto>> projectsTask = apiClient.GetProjectsAsync(id, ProjectsPage, cancellationToken);
        Task<ApiResult<ReviewsDto>> reviewsTask = apiClient.GetReviewsAsync(id, PageNumber, cancellationToken);
        Task<ApiResult<RatingPageDto>> ratingsTask = apiClient.GetBuyerRatingsAsync(id, RatingsPage, cancellationToken);
        Task<ApiResult<OwnVerificationDto>>? ownVerificationTask = null;
        Task<ActiveCommerceState?>? commerceTask = null;
        Task<bool> askForLocationTask;

        if (member.IsYou)
        {
            ManageAccountUrl = AccountServerLinks.ManageAccountUrl(configuration, $"/members/{id}");
            ownVerificationTask = apiClient.GetOwnVerificationAsync(cancellationToken);
            commerceTask = commerceSession.GetAsync(HttpContext, cancellationToken);
            askForLocationTask = Task.FromResult(false);
        }
        else
        {
            askForLocationTask = apiClient.ShouldAskForLocationAsync(member.DistanceKm, cancellationToken);
        }

        await Task.WhenAll(
            listingsTask,
            projectsTask,
            reviewsTask,
            ratingsTask,
            ownVerificationTask ?? Task.CompletedTask,
            commerceTask ?? Task.CompletedTask,
            askForLocationTask);

        MemberListingsDto? listings = (await listingsTask).Value;
        ListingsFailed = listings is null;
        Listings = listings?.Listings ?? [];
        HasMoreListings = listings?.HasMore == true;
        MemberProjectsDto? projects = (await projectsTask).Value;
        ProjectsFailed = projects is null;
        Projects = projects?.Projects ?? [];
        HasMoreProjects = projects?.HasMore == true;
        Reviews = (await reviewsTask).Value;
        BuyerRatings = (await ratingsTask).Value;
        if (ownVerificationTask is not null)
            OwnVerification = (await ownVerificationTask).Value;
        if (commerceTask is not null)
        {
            ActiveCommerceState? commerceState = await commerceTask;
            Commerce = commerceState?.Profile;
            ActiveRole = commerceState?.ActiveRole;
        }

        AskForLocation = await askForLocationTask;
    }

    public async Task<IActionResult> OnPostVouchAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.VouchAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostChampionAsync(Guid id, bool isChampion, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.SetCommunityChampionAsync(id, isChampion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawVouchAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.WithdrawVouchAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostBlockAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.BlockAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostUnblockAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.UnblockAsync(id, cancellationToken), cancellationToken);

    private Task<IActionResult> FinishAsync(Guid id, ApiResult<Done> result, CancellationToken cancellationToken) =>
        this.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => RedirectToPage(new { id }),
                ReloadAsync = async () =>
                {
                    await OnGetAsync(id, cancellationToken);
                    return Page();
                },
                OnFailure = (isConflict, _) =>
                {
                    CannotVouch = isConflict;
                    ChangeFailed = Member is not null && !CannotVouch;
                },
                AddValidationErrors = false
            });
}
