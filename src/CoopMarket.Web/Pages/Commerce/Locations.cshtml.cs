using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler)]
public sealed class LocationsModel(CoopMarketApiClient api) : PageModel
{
    public WholesalerLocationsViewDto? View { get; private set; }

    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? AddressLine1 { get; set; }
    [BindProperty] public string? AddressLine2 { get; set; }
    [BindProperty] public string? Town { get; set; }
    [BindProperty] public string? County { get; set; }
    [BindProperty] public string? Postcode { get; set; }
    [BindProperty] public string? ContactName { get; set; }
    [BindProperty] public string? ContactPhone { get; set; }
    [BindProperty] public Guid? PrimarySalespersonMemberId { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        View = (await api.GetWholesalerLocationsAsync(token)).Value;
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a location name.");
        if (string.IsNullOrWhiteSpace(AddressLine1))
            ModelState.AddModelError(nameof(AddressLine1), "Enter an address.");
        if (string.IsNullOrWhiteSpace(Town))
            ModelState.AddModelError(nameof(Town), "Enter a town.");
        if (string.IsNullOrWhiteSpace(County))
            ModelState.AddModelError(nameof(County), "Choose a county.");
        if (!ModelState.IsValid)
        {
            View = (await api.GetWholesalerLocationsAsync(token)).Value;
            return Page();
        }

        ApiResult<string> result = await api.CreateTradeLocationAsync(
            new CreateTradeLocationInput(
                Name!.Trim(),
                AddressLine1!.Trim(),
                AddressLine2?.Trim(),
                Town!.Trim(),
                County!.Trim(),
                Postcode?.Trim(),
                ContactName?.Trim(),
                ContactPhone?.Trim(),
                PrimarySalespersonMemberId: PrimarySalespersonMemberId),
            token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["LocationStatus"] = "Location created.";
            return RedirectToPage();
        }
        ModelState.AddErrors(result);
        View = (await api.GetWholesalerLocationsAsync(token)).Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAssignPrimaryAsync(
        Guid locationId, Guid? salespersonMemberId, CancellationToken token)
    {
        ApiResult<string> result = await api.AssignPrimarySalespersonAsync(locationId, salespersonMemberId, token);
        TempData[result.Status == HttpStatusCode.OK ? "LocationStatus" : "LocationError"] =
            result.Status == HttpStatusCode.OK
                ? "Primary salesperson updated."
                : result.Errors?.Values.FirstOrDefault()?.FirstOrDefault() ?? "Could not update primary salesperson.";
        return RedirectToPage();
    }
}
