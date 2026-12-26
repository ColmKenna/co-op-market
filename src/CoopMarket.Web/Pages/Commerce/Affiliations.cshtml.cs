using System.Net;
using System.Security.Claims;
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
    public WholesalerAffiliationsDto? Affiliations { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        ApiResult<MemberDto> profile = await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        if (profile.Value is null)
        {
            ApiFailed = true;
            return Page();
        }

        await LoadPageAsync(cancellationToken);
        return Page();
    }

    public Task<IActionResult> OnPostAcceptAsync(Guid affiliationId, CancellationToken cancellationToken) =>
        DecideAsync(affiliationId, accept: true, "Affiliation request accepted.", cancellationToken);

    public Task<IActionResult> OnPostDeclineAsync(Guid affiliationId, CancellationToken cancellationToken) =>
        DecideAsync(affiliationId, accept: false, "Affiliation request declined.", cancellationToken);

    public async Task<IActionResult> OnPostEndAsync(Guid affiliationId, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.EndAffiliationAsync(affiliationId, cancellationToken);
        return await MapMutationResultAsync(result, "Affiliation ended.", cancellationToken);
    }

    private async Task<IActionResult> DecideAsync(
        Guid affiliationId, bool accept, string successMessage, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.DecideAffiliationAsync(affiliationId, accept, cancellationToken);
        return await MapMutationResultAsync(result, successMessage, cancellationToken);
    }

    private async Task<IActionResult> MapMutationResultAsync(
        ApiResult<Done> result, string successMessage, CancellationToken cancellationToken)
    {
        if (result.Value is not null)
        {
            TempData["StatusMessage"] = successMessage;
            return RedirectToPage();
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        if (result.Status is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            TempData["ErrorMessage"] = "That affiliation has already changed.";
            return RedirectToPage();
        }

        ApiFailed = true;
        await LoadPageAsync(cancellationToken);
        return Page();
    }

    private async Task LoadPageAsync(CancellationToken cancellationToken)
    {
        ApiResult<WholesalerAffiliationsDto> result = await apiClient.GetWholesalerAffiliationsAsync(cancellationToken);
        if (result.Value is null)
        {
            ApiFailed = true;
            return;
        }

        Affiliations = result.Value;
    }
}
