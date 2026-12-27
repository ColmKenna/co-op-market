using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Shows an order and its invoice to the buyer and the seller, also while they are suspended.</summary>
[Authorize]
public sealed class DetailsModel(CoopMarketApiClient api) : PageModel
{
    public OrderDto? Order { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        Order = result.Value;
        return result.Status switch
        {
            HttpStatusCode.NotFound => NotFound(),
            HttpStatusCode.Forbidden => Forbid(),
            _ => Page()
        };
    }
}
