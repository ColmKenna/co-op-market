using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Catalogue;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class DetailsModel(CoopMarketApiClient api) : PageModel
{
    public ProductDetailsDto? Product { get; private set; }

    public async Task<IActionResult> OnPostRestockAsync(Guid id, bool subscribe, int? quantity, CancellationToken token)
    {
        var result = await api.SetRestockAsync(id, subscribe, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Value is not null)
        {
            TempData["RestockStatus"] = subscribe ? "We’ll notify you once when this product is back in stock."
                : "Restock notification cancelled.";
            return RedirectToPage(new { id, quantity });
        }
        ModelState.AddModelError("", result.Status == HttpStatusCode.Conflict
            ? "This product is already in stock." : "Unable to update your notification. Please try again.");
        return await OnGetAsync(id, quantity, token);
    }

    /// <summary>The quantity that couldn't go in the cart, and why.</summary>
    public (string? Entered, string Message)? Refused { get; private set; }

    public IActionResult OnPostPrice(Guid id, int? quantity) => RedirectToPage(new { id, quantity });

    public async Task<IActionResult> OnPostCartAsync(Guid id, int? quantity, CancellationToken token)
    {
        string message = "Enter a whole number.";
        if (quantity is { } wanted)
        {
            var result = await api.AddToCartAsync(id, wanted, token);
            if (result.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (result.Value is not null)
            {
                TempData["CartStatus"] = "Added to your cart.";
                return RedirectToPage(new { id, quantity });
            }
            message = result.Errors?.Values.FirstOrDefault()?.FirstOrDefault() ??
                      "Unable to add this product to your cart. Please try again.";
        }
        ModelState.Clear();
        Refused = (Request.Form["quantity"], message);
        return await OnGetAsync(id, null, token);
    }

    public async Task<IActionResult> OnGetAsync(Guid id, int? quantity, CancellationToken token)
    {
        var response = await api.BrowseProductAsync(id, quantity, token);
        if (response.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (response.Status == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError("", "Enter a whole quantity at or above the minimum order.");
            response = await api.BrowseProductAsync(id, null, token);
        }
        Product = response.Value;
        return Page();
    }
}
