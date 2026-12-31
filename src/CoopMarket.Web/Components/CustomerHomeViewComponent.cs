using CoopMarket.Web.Pages;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>What a customer sees on their home dashboard: urgent actions, search, categories, news slot and discovery tabs.</summary>
public sealed class CustomerHomeViewComponent(CoopMarketApiClient api, TimeProvider clock) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(string? displayName, string? activeTab)
    {
        ApiResult<CustomerDashboardDto> result = await api.GetCustomerDashboardAsync(HttpContext.RequestAborted);
        string tab = string.Equals(activeTab, "retailers", StringComparison.OrdinalIgnoreCase) ? "retailers" : "picks";
        return View(new CustomerHome(displayName, result.Value, IrishTime.Today(clock), tab));
    }
}

/// <param name="DisplayName">The member's name for the greeting, if known.</param>
/// <param name="Dashboard">Null when the API can't be reached.</param>
/// <param name="Today">Today in Ireland.</param>
/// <param name="ActiveTab">Either <c>picks</c> or <c>retailers</c>.</param>
public sealed record CustomerHome(
    string? DisplayName, CustomerDashboardDto? Dashboard, DateOnly Today, string ActiveTab);
