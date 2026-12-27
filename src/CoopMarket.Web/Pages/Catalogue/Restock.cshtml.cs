using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Catalogue;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class RestockModel(CoopMarketApiClient api) : PageModel
{
    public RestockDto[]? Requests { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var result = await api.RestockRequestsAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Requests = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        var result = await api.SetRestockAsync(id, false, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is null)
        {
            ModelState.AddModelError("", "Unable to cancel. Please try again.");
            return await OnGetAsync(token);
        }
        TempData["RestockStatus"] = "Restock notification cancelled.";
        return RedirectToPage();
    }
}
