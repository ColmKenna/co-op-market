using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class WholesalersModel(CoopMarketApiClient apiClient) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public WholesalerSearchDto? SearchResults { get; private set; }
    public SalespersonAffiliationsDto? Affiliations { get; private set; }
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

    public async Task<IActionResult> OnPostRequestAsync(
        Guid requestId, Guid businessId, string? note, string? query, int pageNumber, CancellationToken cancellationToken)
    {
        Guid id = requestId == Guid.Empty ? Guid.NewGuid() : requestId;
        ApiResult<Done> result = await apiClient.RequestAffiliationAsync(id, businessId, note, cancellationToken);

        if (result.Value is not null)
        {
            TempData["StatusMessage"] = "Affiliation request sent.";
            return RedirectToPage(new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) });
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        if (result.Status == HttpStatusCode.Conflict)
        {
            TempData["ErrorMessage"] = "You already have a waiting request or an active affiliation with this wholesaler.";
            return RedirectToPage(new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) });
        }

        if (result.Status == HttpStatusCode.NotFound)
        {
            TempData["ErrorMessage"] = "That wholesaler is no longer available.";
            return RedirectToPage(new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) });
        }

        Query = query;
        PageNumber = pageNumber;
        ModelState.Remove(nameof(Query));
        ModelState.Remove(nameof(PageNumber));
        ApiFailed = !ModelState.AddErrors(result);
        await LoadPageAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostEndAsync(
        Guid affiliationId, string? query, int pageNumber, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.EndAffiliationAsync(affiliationId, cancellationToken);

        if (result.Value is not null)
        {
            TempData["StatusMessage"] = "Affiliation ended.";
            return RedirectToPage(new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) });
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        if (result.Status is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            TempData["ErrorMessage"] = "That affiliation has already changed.";
            return RedirectToPage(new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) });
        }

        Query = query;
        PageNumber = pageNumber;
        ModelState.Remove(nameof(Query));
        ModelState.Remove(nameof(PageNumber));
        ApiFailed = true;
        await LoadPageAsync(cancellationToken);
        return Page();
    }

    private async Task LoadPageAsync(CancellationToken cancellationToken)
    {
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        ModelState.Remove(nameof(PageNumber));

        Task<ApiResult<WholesalerSearchDto>> searchTask = apiClient.SearchWholesalersAsync(Query, PageNumber, cancellationToken);
        Task<ApiResult<SalespersonAffiliationsDto>> affiliationsTask = apiClient.GetSalespersonAffiliationsAsync(cancellationToken);
        await Task.WhenAll(searchTask, affiliationsTask);

        ApiResult<WholesalerSearchDto> search = await searchTask;
        ApiResult<SalespersonAffiliationsDto> affiliations = await affiliationsTask;

        if (search.Status == HttpStatusCode.BadRequest)
            ModelState.AddErrors(search);
        else if (search.Value is null)
            ApiFailed = true;

        if (affiliations.Value is null)
            ApiFailed = true;

        SearchResults = search.Value;
        Affiliations = affiliations.Value;
    }
}
