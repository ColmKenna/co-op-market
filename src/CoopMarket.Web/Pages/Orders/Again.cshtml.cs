using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Asks before it copies an earlier order into the cart. The order itself never changes.</summary>
[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class AgainModel(CoopMarketApiClient api) : PageModel
{
    public OrderDto? Order { get; private set; }

    /// <summary>Whether copying didn't work.</summary>
    public bool HasFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.NotFound || result.Value is { IsYours: false })
            return NotFound();
        Order = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        ApiResult<CartCopyDto> result = await api.CopyOrderToCartAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Value is null)
        {
            HasFailed = true;
            return await OnGetAsync(id, token);
        }

        TempData.Tell(result.Value);
        return RedirectToPage("/Cart");
    }
}
