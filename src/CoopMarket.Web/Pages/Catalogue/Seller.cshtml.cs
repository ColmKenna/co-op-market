using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Catalogue;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class SellerModel(CoopMarketApiClient api) : PageModel
{
    public SellerProfileDto? Profile { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CommerceRole role, CancellationToken token)
    {
        var response = await api.BrowseSellerAsync(id, role, token);
        if (response.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Profile = response.Value;
        return Page();
    }
}
