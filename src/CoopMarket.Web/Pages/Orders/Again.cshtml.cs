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
        (OrderDto? order, IActionResult? failure) = await this.LoadOwnedOrderAsync(api, id, token);
        if (failure is not null)
            return failure;
        Order = order;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        ApiResult<CartCopyDto> result = await api.CopyOrderToCartAsync(id, token);
        if (result.Value is not null)
        {
            TempData.Tell(result.Value);
            return RedirectToPage("/Cart");
        }

        if (result.Status is HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status is HttpStatusCode.NotFound)
            return NotFound();

        HasFailed = true;
        return await OnGetAsync(id, token);
    }
}
