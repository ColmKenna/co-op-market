using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Checkout;

/// <summary>Shows everything that the buyer agrees to on one page, and orders it. It works without scripts.</summary>
[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    /// <summary>Stays the same however often this page is sent, so that it orders only once.</summary>
    [BindProperty] public Guid CheckoutId { get; set; }

    [BindProperty] public string? Fingerprint { get; set; }
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? Line1 { get; set; }
    [BindProperty] public string? Line2 { get; set; }
    [BindProperty] public string? Town { get; set; }
    [BindProperty] public string? County { get; set; }
    [BindProperty] public string? Postcode { get; set; }
    [BindProperty] public Guid[] CollectFrom { get; set; } = [];
    [BindProperty] public string? Reference { get; set; }
    [BindProperty] public DateOnly? WishedOn { get; set; }
    [BindProperty] public bool SaveContact { get; set; }
    [BindProperty] public bool ConfirmOrder { get; set; }

    public CheckoutReviewDto? Review { get; private set; }
    public string[] Counties { get; private set; } = [];

    /// <summary>Whether nothing was ordered, because it isn't what the buyer looked at any more.</summary>
    public bool HasChanged { get; private set; }

    /// <summary>Whether it is unknown if the order arrived. Sending the page again is safe.</summary>
    public bool IsUncertain { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        CheckoutId = Guid.NewGuid();
        return await ShowAsync(isNew: true, token);
    }

    /// <summary>Works out the cost for another county, or for collecting.</summary>
    public Task<IActionResult> OnPostCostAsync(CancellationToken token)
    {
        ModelState.Clear();
        return ShowAsync(isNew: false, token);
    }

    public async Task<IActionResult> OnPostRepairAsync(CancellationToken token)
    {
        ApiResult<CartCopyDto> result = await api.RepairCartAsync(token);
        if (result.Value is null)
            return await ShowAsync(isNew: false, token);
        TempData["CartStatus"] = "We took out what you can't buy, and changed quantities to what is left. Check your cart before you order.";
        if (CartWords.Describe(result.Value) is { } changes)
            TempData["CartChanges"] = changes;
        return RedirectToPage("/Cart");
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        if (!ConfirmOrder)
            ModelState.AddModelError(nameof(ConfirmOrder), "Confirm that you agree to pay for this order.");

        if (!ModelState.IsValid)
            return await ShowAsync(isNew: false, token);

        ApiResult<Done> result = await api.PlaceOrdersAsync(
            new PlaceOrderInput(
                CheckoutId, Fingerprint, new ContactDto(Name, Phone, Line1, Line2, Town, County, Postcode), CollectFrom, Reference,
                WishedOn, SaveContact), token);
        if (result.Value is not null)
            return RedirectToPage("/Checkout/Placed", new { id = CheckoutId });
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();

        HasChanged = result.Status == HttpStatusCode.Conflict;
        IsUncertain = !ModelState.AddErrors(result) && !HasChanged;
        return await ShowAsync(isNew: false, token);
    }

    private async Task<IActionResult> ShowAsync(bool isNew, CancellationToken token)
    {
        if (isNew)
        {
            // The first review depends on the saved address. Subsequent posts already carry the county.
            var contact = await api.GetCheckoutContactAsync(token);
            if (contact.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (contact.Value is not { } known)
                return Page();
            Counties = known.Counties;
            (Name, Phone, Line1, Line2, Town, County, Postcode) = known.Contact;
            Review = known.Review;
        }
        else
            Counties = [.. CoopMarket.Modules.DeliveryRegions.Counties];

        // Older APIs return just the contact on the first request.
        if (Review is null)
        {
            var review = await api.ReviewCheckoutAsync(Counties.Contains(County) ? County : null, CollectFrom, token);
            if (review.Status == HttpStatusCode.Forbidden)
                return Forbid();
            Review = review.Value;
        }
        if (Review is { Sellers.Length: 0 })
        {
            // Perhaps they ordered it in another tab.
            return RedirectToPage("/Cart");
        }

        return Page();
    }
}
