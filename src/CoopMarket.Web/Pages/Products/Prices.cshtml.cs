using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Products;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Salesperson)]
public sealed class PricesModel(CoopMarketApiClient api) : PageModel
{
    public sealed class TierRow
    {
        public CommerceRole? Role { get; set; }
        public int? Quantity { get; set; }
        public decimal? Price { get; set; }
    }

    [BindProperty] public string? Version { get; set; }
    [BindProperty] public decimal? UnitPrice { get; set; }
    [BindProperty] public decimal VatRate { get; set; }
    [BindProperty] public decimal? SalePrice { get; set; }
    [BindProperty] public DateOnly? SaleFrom { get; set; }
    [BindProperty] public DateOnly? SaleUntil { get; set; }
    [BindProperty] public List<TierRow> Rows { get; set; } = [];
    public SellerPricingDto? Product { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        var result = await api.GetPricesAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not { } product)
            return Page();
        Product = product;
        Version = product.Version;
        UnitPrice = product.UnitPrice;
        VatRate = product.VatRate;
        SalePrice = product.SalePrice;
        SaleFrom = product.SaleFrom;
        SaleUntil = product.SaleUntil;
        Rows = [.. product.Tiers.Select(t => new TierRow { Role = t.Role, Quantity = t.Quantity, Price = t.Price })];
        if (product.SellerRole == CommerceRole.Wholesaler && Rows.Count < 100)
            Rows.Add(new());
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, bool add, CancellationToken token)
    {
        if (add && Rows.Count < 100)
            Rows.Add(new());
        if (!add && ModelState.IsValid)
        {
            var tiers = Rows.Where(r => r.Price.HasValue || r.Quantity.HasValue)
                .Select(r => new PriceRowDto(r.Role, r.Quantity ?? 0, r.Price ?? 0)).ToArray();
            var input = new PriceChangeDto(Version ?? "", UnitPrice ?? 0, VatRate, SalePrice, SaleFrom, SaleUntil, tiers);
            var result = await api.SavePricesAsync(id, input, token);
            if (result.Value is not null)
            {
                TempData["StatusMessage"] = "Prices saved.";
                return RedirectToPage(new { id });
            }
            if (result.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (result.Status == HttpStatusCode.Conflict)
            {
                TempData["Warning"] = "The product changed elsewhere. Review the current prices before saving.";
                return RedirectToPage(new { id });
            }
            if (!ModelState.AddErrors(result))
                ModelState.AddModelError("", "Unable to save prices. Please try again.");
        }
        var current = await api.GetPricesAsync(id, token);
        if (current.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Product = current.Value;
        return Page();
    }
}
