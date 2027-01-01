using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Locations;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    public MyLocationsViewDto? MyLocations { get; private set; }
    public SalespersonLocationSearchItemDto[] SearchResults { get; private set; } = [];

    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public string? SearchQuery { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        Task<ApiResult<MyLocationsViewDto>> mineTask = api.GetMyLocationsAsync(Query, token);
        Task<ApiResult<SalespersonLocationSearchPageDto>> searchTask = api.SearchSalespersonLocationsAsync(SearchQuery, null, token);
        await Task.WhenAll(mineTask, searchTask);

        MyLocations = (await mineTask).Value;
        SearchResults = (await searchTask).Value?.Items ?? [];
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(Guid locationId, CancellationToken token)
    {
        ApiResult<string> result = await api.SelfAssignLocationAsync(locationId, token);
        TempData[result.Status is HttpStatusCode.Created or HttpStatusCode.OK ? "LocationStatus" : "LocationError"] =
            result.Status is HttpStatusCode.Created or HttpStatusCode.OK
                ? "Location added to your active list."
                : result.Status == HttpStatusCode.Conflict
                    ? "That location is already on your list."
                    : "Could not add that location.";
        return RedirectToPage(new { query = Query, searchQuery = SearchQuery });
    }

    public async Task<IActionResult> OnPostRemoveAsync(
        Guid locationId, bool confirmAdminAssigned, CancellationToken token)
    {
        ApiResult<Done> result = await api.RemoveMyLocationAsync(locationId, confirmAdminAssigned, token);
        TempData[result.Status == HttpStatusCode.NoContent ? "LocationStatus" : "LocationError"] =
            result.Status == HttpStatusCode.NoContent
                ? "Location removed from your active list."
                : result.Status == HttpStatusCode.Conflict
                    ? "This location was assigned by a Wholesaler Admin. Confirm removal to proceed."
                    : "Could not remove that location.";
        return RedirectToPage(new { query = Query, searchQuery = SearchQuery });
    }
}
