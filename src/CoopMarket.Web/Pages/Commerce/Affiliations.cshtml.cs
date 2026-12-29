using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler)]
public sealed class AffiliationsModel(CoopMarketApiClient apiClient) : PageModel
{
    [BindProperty(SupportsGet = true)] public int ActivePage { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public int PendingPage { get; set; } = 1;

    public WholesalerAffiliationsDto? Affiliations { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await this.EnsureOwnProfileOrFailAsync(apiClient, failed => ApiFailed = failed, cancellationToken) is { } failure)
            return failure;

        await LoadPageAsync(cancellationToken);
        return Page();
    }

    public Task<IActionResult> OnPostAcceptAsync(Guid affiliationId, bool fromHome, CancellationToken cancellationToken) =>
        DecideAsync(affiliationId, accept: true, fromHome, "Affiliation request accepted.", cancellationToken);

    public Task<IActionResult> OnPostDeclineAsync(Guid affiliationId, bool fromHome, CancellationToken cancellationToken) =>
        DecideAsync(affiliationId, accept: false, fromHome, "Affiliation request declined.", cancellationToken);

    public async Task<IActionResult> OnPostEndAsync(Guid affiliationId, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.EndAffiliationAsync(affiliationId, cancellationToken);
        return await MapMutationResultAsync(result, "Affiliation ended.", cancellationToken);
    }

    private async Task<IActionResult> DecideAsync(
        Guid affiliationId, bool accept, bool fromHome, string successMessage, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.DecideAffiliationAsync(affiliationId, accept, cancellationToken);
        IActionResult answer = await MapMutationResultAsync(result, successMessage, cancellationToken);
        // A redirect without a page is one back to this page.
        return fromHome && answer is RedirectToPageResult { PageName: null } ? RedirectToPage("/Index") : answer;
    }

    private Task<IActionResult> MapMutationResultAsync(
        ApiResult<Done> result, string successMessage, CancellationToken cancellationToken) =>
        this.FinishMutationAsync(
            result,
            new MutationRedirectOptions<Done>
            {
                SuccessMessage = successMessage,
                ReloadAsync = () => LoadPageAsync(cancellationToken),
                SetApiFailed = failed => ApiFailed = failed,
                ConflictMessage = "That affiliation has already changed.",
                NotFoundMessage = "That affiliation has already changed."
            });

    private async Task LoadPageAsync(CancellationToken cancellationToken)
    {
        ActivePage = PageNumberClamp.Clamp(ActivePage);
        PendingPage = PageNumberClamp.Clamp(PendingPage);
        ApiResult<WholesalerAffiliationsDto> result = await apiClient.GetWholesalerAffiliationsAsync(cancellationToken, ActivePage, PendingPage);
        if (result.Value is null)
        {
            ApiFailed = true;
            return;
        }

        Affiliations = result.Value;
    }
}
