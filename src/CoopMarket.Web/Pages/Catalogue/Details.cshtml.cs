using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Catalogue;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class DetailsModel(CoopMarketApiClient api, ActiveCommerceSession commerceSession) : PageModel
{
    public ProductDetailsDto? Product { get; private set; }
    public bool CanProposeToRetailer { get; private set; }
    public MeetingRetailerDto[] Retailers { get; private set; } = [];

    [BindProperty] public Guid ProposedRetailerId { get; set; }
    [BindProperty] public string? ProposalNote { get; set; }

    public async Task<IActionResult> OnPostProposeAsync(Guid id, int? quantity, CancellationToken token)
    {
        Product = (await api.BrowseProductAsync(id, quantity, token)).Value;
        if (Product is null)
            return NotFound();

        await LoadOutreachStateAsync(token);
        if (!CanProposeToRetailer)
            return Forbid();

        if (ProposedRetailerId == Guid.Empty)
            ModelState.AddModelError(nameof(ProposedRetailerId), "Choose a retailer.");
        string? note = string.IsNullOrWhiteSpace(ProposalNote) ? null : ProposalNote.Trim();
        if (note?.Length > 500)
            ModelState.AddModelError(nameof(ProposalNote), "Note must be at most 500 characters.");
        if (!ModelState.IsValid)
            return Page();

        var result = await api.SendProductOutreachAsync(
            new SendProductOutreachInput(Product.Seller.Business.Id, ProposedRetailerId, id, note), token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["OutreachStatus"] = "Product shared with the retailer.";
            return RedirectToPage(new { id, quantity });
        }
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();

        ModelState.AddErrors(result);
        if (ModelState.IsValid)
            ModelState.AddModelError(string.Empty, "Unable to share this product right now. Please try again.");
        return Page();
    }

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
        await LoadOutreachStateAsync(token);
        return Page();
    }

    private async Task LoadOutreachStateAsync(CancellationToken token)
    {
        if (Product is null)
            return;

        CommerceRole? activeRole = (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole;
        if (activeRole != CommerceRole.Salesperson)
            return;

        MeetingsViewDto? meetings = (await api.GetMeetingsAsync(token)).Value;
        if (meetings is null || !meetings.AffiliatedWholesalers.Any(w => w.BusinessId == Product.Seller.Business.Id))
            return;

        CanProposeToRetailer = true;
        Retailers = (await api.GetMeetingRetailersAsync(null, token)).Value?.Items ?? [];
    }
}
