using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>What waits for a wholesaler on their home page: orders, low stock and salespeople. Their sales are below it.</summary>
public sealed class WholesalerQueuesViewComponent(CoopMarketApiClient api) : ViewComponent
{
    /// <summary>How many rows each panel shows.</summary>
    public const int Limit = 5;

    public async Task<IViewComponentResult> InvokeAsync()
    {
        CancellationToken token = HttpContext.RequestAborted;
        Task<ApiResult<SalesDto>> sales = api.GetSalesAsync(token);
        Task<ApiResult<LowStockDto>> stock = api.GetLowStockAsync(token);
        Task<ApiResult<WholesalerAffiliationsDto>> affiliations = api.GetWholesalerAffiliationsAsync(token);
        await Task.WhenAll(sales, stock, affiliations);
        var requests = (await affiliations).Value;
        return View(new WholesalerQueues((await sales).Value, (await stock).Value, requests?.Pending, requests?.MorePending == true));
    }
}

/// <summary>Each part is null when it can't be shown.</summary>
/// <param name="Requests">The first page of salespeople who asked to represent the wholesaler, the newest first.</param>
public sealed record WholesalerQueues(SalesDto? Sales, LowStockDto? Stock, IReadOnlyList<WholesalerAffiliationDto>? Requests, bool MorePending = false);
