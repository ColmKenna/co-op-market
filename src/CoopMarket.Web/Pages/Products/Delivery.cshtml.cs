using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Products;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)]
public sealed class DeliveryModel(CoopMarketApiClient api) : PageModel
{
    [BindProperty] public Guid Version { get; set; }
    [BindProperty] public bool Collection { get; set; }
    [BindProperty] public Dictionary<string, decimal?> Fees { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var response = await api.GetDeliveryAsync(token);
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (response.Value is { } settings)
        {
            Version = settings.Version;
            Collection = settings.Collection;
            Fees = settings.Fees;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        if (ModelState.IsValid)
        {
            var response = await api.SaveDeliveryAsync(new DeliveryDto(Version, Collection, Fees), token);
            if (response.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (response.Status == HttpStatusCode.Conflict)
            {
                TempData["Warning"] = "These settings changed. Review the current fees and try again.";
                return RedirectToPage();
            }
            if (response.Value is not null)
            {
                TempData["StatusMessage"] = "Delivery and collection saved.";
                return RedirectToPage();
            }
            if (!ModelState.AddErrors(response))
                ModelState.AddModelError("", "Unable to save delivery settings. Please try again.");
        }
        return Page();
    }
}
