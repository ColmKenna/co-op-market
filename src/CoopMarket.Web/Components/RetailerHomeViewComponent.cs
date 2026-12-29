using CoopMarket.Web.Pages;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>What needs a retailer most, and wholesalers that they could buy from.</summary>
public sealed class RetailerHomeViewComponent(CoopMarketApiClient api, TimeProvider clock) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(bool includeSales = false)
    {
        CancellationToken token = HttpContext.RequestAborted;
        Task<ApiResult<PurchasesDto>> purchases = api.GetPurchasesAsync(token);
        Task<ApiResult<SuggestedWholesalersDto>> wholesalers = api.GetSuggestedWholesalersAsync(token);
        var sales = includeSales ? api.GetSalesAsync(token) : null;
        if (sales is null)
            await Task.WhenAll(purchases, wholesalers);
        else
            await Task.WhenAll(purchases, wholesalers, sales);
        return View(new RetailerHome((await purchases).Value, (await wholesalers).Value, IrishTime.Today(clock))
        {
            IncludeSales = includeSales,
            Sales = sales is null ? null : (await sales).Value
        });
    }
}

/// <summary>Each part is null when it can't be shown.</summary>
/// <param name="Today">Today in Ireland.</param>
public sealed record RetailerHome(PurchasesDto? Purchases, SuggestedWholesalersDto? Suggested, DateOnly Today)
{
    public bool IncludeSales { get; init; }
    public SalesDto? Sales { get; init; }
}
