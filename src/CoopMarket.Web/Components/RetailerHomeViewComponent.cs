using CoopMarket.Web.Pages;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>What needs a retailer most, and wholesalers that they could buy from.</summary>
public sealed class RetailerHomeViewComponent(CoopMarketApiClient api, TimeProvider clock) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        CancellationToken token = HttpContext.RequestAborted;
        Task<ApiResult<PurchasesDto>> purchases = api.GetPurchasesAsync(token);
        Task<ApiResult<SuggestedWholesalersDto>> wholesalers = api.GetSuggestedWholesalersAsync(token);
        await Task.WhenAll(purchases, wholesalers);
        return View(new RetailerHome((await purchases).Value, (await wholesalers).Value, IrishTime.Today(clock)));
    }
}

/// <summary>Each part is null when it can't be shown.</summary>
/// <param name="Today">Today in Ireland.</param>
public sealed record RetailerHome(PurchasesDto? Purchases, SuggestedWholesalersDto? Suggested, DateOnly Today);
