using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Checkout;

[Authorize]
public sealed class PlacedModel(CoopMarketApiClient api) : PageModel
{
    public OrderSummaryDto[]? Orders { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderSummaryDto[]> result = await api.GetPlacedOrdersAsync(id, token);
        Orders = result.Value;
        return result.Status switch
        {
            HttpStatusCode.NotFound => NotFound(),
            HttpStatusCode.Forbidden => Forbid(),
            _ => Page()
        };
    }
}
