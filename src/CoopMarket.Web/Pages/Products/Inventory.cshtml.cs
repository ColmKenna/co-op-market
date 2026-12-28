using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Products;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Salesperson)]
public sealed class InventoryModel(CoopMarketApiClient api) : PageModel
{
    [BindProperty] public string? Version { get; set; }
    [BindProperty] public int Available { get; set; }
    [BindProperty] public int LowStockThreshold { get; set; }
    [BindProperty] public bool AutoHide { get; set; }

    public InventoryDto? Stock { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        var result = await api.GetInventoryAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is { } stock)
        {
            Stock = stock;
            Version = stock.Version;
            Available = stock.Available;
            LowStockThreshold = stock.LowStockThreshold;
            AutoHide = stock.AutoHide;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        if (ModelState.IsValid)
        {
            var input = new StockInput(Version ?? "", Available, LowStockThreshold, AutoHide);
            var result = await api.SaveInventoryAsync(id, input, token);
            if (result.Value is not null)
            {
                TempData["StatusMessage"] = "Inventory updated.";
                return RedirectToPage(new { id });
            }
            if (result.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (result.Status == HttpStatusCode.Conflict)
            {
                TempData["Warning"] = "Stock or product details changed. Review the current values and try again.";
                return RedirectToPage(new { id });
            }
            if (!ModelState.AddErrors(result))
                ModelState.AddModelError("", "Unable to update inventory. Please try again.");
        }
        return await OnGetAsync(id, token);
    }
}
