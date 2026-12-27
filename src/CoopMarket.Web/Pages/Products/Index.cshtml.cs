using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Products;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)]
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Sku { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Unit { get; set; }
    [BindProperty] public int MinimumOrderQuantity { get; set; } = 1;
    [BindProperty] public Guid? CategoryId { get; set; }
    [BindProperty] public string? NewCategory { get; set; }
    [BindProperty] public bool PublishOnCompletion { get; set; }

    public SellerCatalogueDto? Catalogue { get; private set; }
    public bool SaveFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        ApiResult<SellerCatalogueDto> result = await api.GetProductsAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Catalogue = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        if (!ModelState.IsValid)
            return await OnGetAsync(token);

        var input = new DraftInput(Name, Sku, Description, Unit, MinimumOrderQuantity,
            CategoryId, NewCategory, PublishOnCompletion);
        ApiResult<ProductCreatedDto> result = await api.CreateDraftAsync(input, token);
        if (result.Value is not null)
        {
            TempData["StatusMessage"] = "Product saved as a draft.";
            return RedirectToPage();
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        SaveFailed = !ModelState.AddErrors(result);
        return await OnGetAsync(token);
    }
}
