using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class CartModel(CoopMarketApiClient api, ActiveCommerceSession commerceSession) : PageModel
{
    public CartDto? Cart { get; private set; }

    /// <summary>Private customers see prices with VAT, everyone else without.</summary>
    public bool ShowsPricesWithVat { get; private set; }

    /// <summary>The line whose new quantity was refused, and why.</summary>
    public (Guid ProductId, string? Entered, string Message)? Refused { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var result = await api.GetCartAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Cart = result.Value;
        ShowsPricesWithVat = (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole == CommerceRole.Customer;
        return Page();
    }

    public async Task<IActionResult> OnPostQuantityAsync(Guid id, int? quantity, CancellationToken token)
    {
        if (quantity is not { } wanted)
            return await RefuseAsync(id, "Enter a whole number.", token);

        var result = await api.SetCartQuantityAsync(id, wanted, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is null)
            return await RefuseAsync(
                id, result.Errors?.Values.FirstOrDefault()?.FirstOrDefault() ?? "Unable to change the quantity. Please try again.",
                token);
        TempData["CartStatus"] = "Quantity changed.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid id, CancellationToken token)
    {
        var result = await api.RemoveFromCartAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is null)
            return await RefuseAsync(id, "Unable to remove this product. Please try again.", token);
        TempData["CartStatus"] = "Product removed.";
        return RedirectToPage();
    }

    private Task<IActionResult> RefuseAsync(Guid id, string message, CancellationToken token)
    {
        Refused = (id, Request.Form["quantity"], message);
        return OnGetAsync(token);
    }
}
