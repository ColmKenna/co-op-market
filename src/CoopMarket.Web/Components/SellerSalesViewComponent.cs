using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>What a retailer sold this month. Wholesalers see the same below their <see cref="WholesalerQueuesViewComponent" />.</summary>
public sealed class SellerSalesViewComponent(CoopMarketApiClient api) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() =>
        View((await api.GetSalesAsync(HttpContext.RequestAborted)).Value);
}
