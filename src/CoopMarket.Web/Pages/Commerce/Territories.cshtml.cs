using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler)]
public sealed class TerritoriesModel(CoopMarketApiClient api) : PageModel
{
    public TerritoriesViewDto? View { get; private set; }

    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string[] Counties { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        View = (await api.GetTerritoriesAsync(token)).Value;
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a territory name.");
        if (Counties.Length == 0)
            ModelState.AddModelError(nameof(Counties), "Choose at least one county for this territory.");
        if (!ModelState.IsValid)
        {
            View = (await api.GetTerritoriesAsync(token)).Value;
            return Page();
        }

        ApiResult<string> result = await api.CreateTerritoryAsync(
            new SaveTerritoryInput(Name!.Trim(), Description?.Trim(), Counties), token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["TerritoryStatus"] = "Territory created.";
            return RedirectToPage();
        }
        if (result.Status == HttpStatusCode.Conflict)
        {
            TempData["TerritoryError"] = "A territory with that name already exists.";
            return RedirectToPage();
        }
        ModelState.AddErrors(result);
        View = (await api.GetTerritoriesAsync(token)).Value;
        return Page();
    }

    public async Task<IActionResult> OnPostUpdateAsync(
        Guid id, string? name, string? description, string[]? counties, CancellationToken token)
    {
        ApiResult<string> result = await api.UpdateTerritoryAsync(
            id, new SaveTerritoryInput(name?.Trim() ?? "", description?.Trim(), counties ?? []), token);
        TempData[result.Status == HttpStatusCode.OK ? "TerritoryStatus" : "TerritoryError"] =
            result.Status == HttpStatusCode.OK
                ? "Territory updated."
                : result.Status == HttpStatusCode.Conflict
                    ? "That territory name is already in use or the territory is inactive."
                    : result.Errors?.Values.FirstOrDefault()?.FirstOrDefault() ?? "Could not update territory.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeactivateAsync(Guid id, CancellationToken token)
    {
        ApiResult<string> result = await api.DeactivateTerritoryAsync(id, token);
        TempData[result.Status == HttpStatusCode.OK ? "TerritoryStatus" : "TerritoryError"] =
            result.Status == HttpStatusCode.OK
                ? "Territory deactivated and kept for historical reference."
                : result.Status == HttpStatusCode.Conflict
                    ? "Remove all assigned salespeople before deactivating this territory."
                    : "Could not deactivate territory.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAssignAsync(Guid id, Guid salespersonMemberId, CancellationToken token)
    {
        ApiResult<string> result = await api.AssignSalespersonToTerritoryAsync(id, salespersonMemberId, token);
        TempData[result.Status is HttpStatusCode.Created or HttpStatusCode.OK ? "TerritoryStatus" : "TerritoryError"] =
            result.Status is HttpStatusCode.Created or HttpStatusCode.OK
                ? "Salesperson assigned to territory."
                : result.Status == HttpStatusCode.Conflict
                    ? "That salesperson is already assigned to this territory."
                    : result.Errors?.Values.FirstOrDefault()?.FirstOrDefault() ?? "Could not assign salesperson.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUnassignAsync(Guid id, Guid salespersonMemberId, CancellationToken token)
    {
        ApiResult<Done> result = await api.RemoveSalespersonFromTerritoryAsync(id, salespersonMemberId, token);
        TempData[result.Status == HttpStatusCode.NoContent ? "TerritoryStatus" : "TerritoryError"] =
            result.Status == HttpStatusCode.NoContent
                ? "Salesperson removed from territory."
                : "Could not remove salesperson from territory.";
        return RedirectToPage();
    }
}
