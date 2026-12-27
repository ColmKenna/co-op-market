using System.ComponentModel.DataAnnotations;
using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Credit;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)]
public sealed class BuyerModel(CoopMarketApiClient api) : PageModel
{
    /// <summary>Null for what the seller set for everyone.</summary>
    [BindProperty] public PaymentTerm? Term { get; set; }

    [BindProperty] public LimitChoice LimitChoice { get; set; }

    [BindProperty]
    [Range(0, 9999999999.99, ErrorMessage = "Enter an amount in euro of 0 or more.")]
    public decimal? CreditLimit { get; set; }

    [BindProperty] public BuyerStatus Status { get; set; }

    public BuyerDto? Buyer { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        if (await LoadAsync(id, token) is { } refusal)
            return refusal;
        if (Buyer is { } buyer)
            (Term, LimitChoice, CreditLimit, Status) = (buyer.Term, buyer.LimitChoice, buyer.CreditLimit, buyer.Status);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        if (ModelState.IsValid)
        {
            var response = await api.SaveBuyerAsync(id, Term, LimitChoice, CreditLimit, Status, token);
            if (response.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (response.Status == HttpStatusCode.NotFound)
                return NotFound();
            if (response.Value is not null)
            {
                TempData["StatusMessage"] = "Buyer saved. New terms apply to new orders.";
                return RedirectToPage("/Credit/Index");
            }
            if (!ModelState.AddErrors(response))
                ModelState.AddModelError("", "Unable to save this buyer. Please try again.");
        }
        return await LoadAsync(id, token) ?? Page();
    }

    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken token)
    {
        var response = await api.GetBuyerAsync(id, token);
        Buyer = response.Value;
        return response.Status switch
        {
            HttpStatusCode.Forbidden => Forbid(),
            HttpStatusCode.NotFound => NotFound(),
            _ => null
        };
    }
}
