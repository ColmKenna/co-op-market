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

    /// <summary>What buyers think of the seller, or null when that couldn't be read.</summary>
    public RatingPageDto? Ratings { get; private set; }

    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public async Task<IActionResult> OnGetAsync(Guid id, CommerceRole role, CancellationToken token)
    {
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        var response = await api.GetStorefrontAsync(id, role, PageNumber, token);
        if (response.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Profile = response.Value;
        if (Profile is not null)
            Ratings = Profile.Reviews ?? (await api.GetSellerRatingsAsync(id, role, PageNumber, token)).Value;
        return Page();
    }
}
