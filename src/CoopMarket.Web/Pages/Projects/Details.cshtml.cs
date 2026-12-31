using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Projects;

[AllowAnonymous]
public sealed class DetailsModel(
    CoopMarketApiClient apiClient,
    MemberStanding standing,
    IConfiguration configuration) : PageModel
{
    public bool AllowRegistration { get; } = configuration.GetValue<bool>("Accounts:AllowRegistration");

    public static readonly IReadOnlyList<(int Rating, string Name)> Ratings =
        [(5, "5, excellent"), (4, "4, good"), (3, "3, all right"), (2, "2, poor"), (1, "1, bad")];

    [BindProperty(SupportsGet = true)] public string? Place { get; set; }
    [BindProperty(SupportsGet = true)] public int? Radius { get; set; }
    [BindProperty(SupportsGet = true)] public bool OpenOnly { get; set; }
    [BindProperty(SupportsGet = true)] public int? PageNumber { get; set; }

    [BindProperty] public string? Note { get; set; }
    [BindProperty] public Guid SubjectId { get; set; }
    [BindProperty] public int? Rating { get; set; }
    [BindProperty] public string? Comment { get; set; }

    public string Address => Request.Path + Request.QueryString;

    public ProjectDto? Project { get; private set; }
    public bool ApiFailed { get; private set; }
    public bool IsSuspended { get; private set; }
    public bool AskForLocation { get; private set; }
    public bool ConflictOccurred { get; private set; }

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<ProjectDto> result = await apiClient.GetProjectAsync(id, cancellationToken);
        Project = result.Value;
        if (Project is null)
        {
            ApiFailed = this.SetMissingStatus(result.Status);
            return;
        }

        Task<SuspensionNoticeDto?> suspensionTask = standing.FindSuspensionAsync(HttpContext);
        Task<bool> askForLocationTask = User.HasDisplayName() && !Project.IsYours
            ? apiClient.ShouldAskForLocationAsync(Project.DistanceKm, cancellationToken)
            : Task.FromResult(false);
        await Task.WhenAll(suspensionTask, askForLocationTask);

        IsSuspended = await suspensionTask is not null;
        AskForLocation = await askForLocationTask;
    }

    public async Task<IActionResult> OnPostCommitAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.CommitToProjectAsync(id, Note, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWaitlistAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.JoinProjectWaitlistAsync(id, Note, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.WithdrawProjectCommitmentAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostCloseAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.CloseProjectAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.CancelProjectAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostReviewAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(
            id,
            await apiClient.SaveProjectReviewAsync(id, SubjectId, Rating, Comment, cancellationToken),
            cancellationToken);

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
                OnFailure = (isConflict, apiFailed) =>
                {
                    ConflictOccurred = isConflict;
                    ApiFailed |= apiFailed;
                }
            });
}
