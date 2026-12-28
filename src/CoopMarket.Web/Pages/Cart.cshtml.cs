using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class CartModel(CoopMarketApiClient api, ActiveCommerceSession commerceSession, CartCount? cartCount = null) : PageModel
{
    public CartDto? Cart { get; private set; }

    /// <summary>Private customers see prices with VAT, everyone else without.</summary>
    public bool ShowsPricesWithVat { get; private set; }

    /// <summary>The line whose new quantity was refused, and why.</summary>
    public (Guid ProductId, string? Entered, string Message)? Refused { get; private set; }

    /// <summary>Whether reopening or copying the cart didn't work.</summary>
    public bool HasFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        long generation = cartCount?.CaptureGeneration() ?? 0;
        var result = await api.GetCartAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Cart = result.Value;
        var activeRole = (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole;
        ShowsPricesWithVat = activeRole == CommerceRole.Customer;
        if (activeRole is { } role)
            cartCount?.Seed(role, Cart, generation);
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

    public async Task<IActionResult> OnPostReopenAsync(CancellationToken token)
    {
        var result = await api.ReopenCartAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is null)
        {
            // After a conflict the page offers to copy it instead.
            HasFailed = result.Status != HttpStatusCode.Conflict;
            return await OnGetAsync(token);
        }

        return RedirectToPage("/CartChanges");
    }

    public async Task<IActionResult> OnPostCopyAsync(CancellationToken token)
    {
        var result = await api.RepairCartAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is null)
        {
            HasFailed = true;
            return await OnGetAsync(token);
        }

        TempData.Tell(result.Value);
        return RedirectToPage();
    }

    private Task<IActionResult> RefuseAsync(Guid id, string message, CancellationToken token)
    {
        Refused = (id, Request.Form["quantity"], message);
        ModelState.Remove("quantity");
        return OnGetAsync(token);
    }
}
