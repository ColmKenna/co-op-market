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
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    [BindProperty] public PaymentTerm BusinessTerm { get; set; }
    [BindProperty] public PaymentTerm PrivateTerm { get; set; }

    [BindProperty]
    [Range(0, 9999999999.99, ErrorMessage = "Enter an amount in euro of 0 or more.")]
    public decimal? CreditLimit { get; set; }

    /// <summary>The API checks its length, because browsers send two characters for each new line.</summary>
    [BindProperty] public string? PaymentInstructions { get; set; }

    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;

    public CreditDto? Credit { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        if (await LoadAsync(token) is { } refusal)
            return refusal;
        if (Credit is { } credit)
            (BusinessTerm, PrivateTerm, CreditLimit, PaymentInstructions) =
                (credit.BusinessTerm, credit.PrivateTerm, credit.CreditLimit, credit.PaymentInstructions);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        if (ModelState.IsValid)
        {
            var response = await api.SaveCreditAsync(BusinessTerm, PrivateTerm, CreditLimit, PaymentInstructions, token);
            if (response.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (response.Value is not null)
            {
                TempData["StatusMessage"] = "Payment terms saved. They apply to new orders.";
                return RedirectToPage();
            }
            if (!ModelState.AddErrors(response))
                ModelState.AddModelError("", "Unable to save your payment terms. Please try again.");
        }
        return await LoadAsync(token) ?? Page();
    }

    private async Task<IActionResult?> LoadAsync(CancellationToken token)
    {
        Number = Math.Max(Number, 1);
        var response = await api.GetCreditAsync(Number, token);
        Credit = response.Value;
        return response.Status == HttpStatusCode.Forbidden ? Forbid() : null;
    }
}
