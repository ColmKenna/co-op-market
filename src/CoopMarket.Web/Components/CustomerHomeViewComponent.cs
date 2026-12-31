using CoopMarket.Web.Pages;
using CoopMarket.Web.Pages.Orders;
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
    string? DisplayName, CustomerDashboardDto? Dashboard, DateOnly Today, string ActiveTab)
{
    public int PendingCount => (Dashboard?.Purchases.PendingCount ?? 0) + (Dashboard?.BuyingGroups?.PendingCount ?? 0);

    public CustomerAction[] PendingActions()
    {
        if (Dashboard is null)
            return [];

        var actions = new List<CustomerAction>();
        foreach (var pending in Dashboard.Purchases.Pending)
        {
            var order = pending.Order;
            bool overdue = pending.Task == OrderTask.Pay;
            string detail = $"€{order.Total:N2}" + (overdue ? $" · {OrderWords.DescribeDue(order, Today)}" : "");
            actions.Add(new CustomerAction(overdue ? 0 : 4, OrderWords.Describe(pending), detail,
                "/Orders/Details", order.Id, $"Open order {order.Number}"));
        }
        foreach (var group in Dashboard.BuyingGroups?.Pending ?? [])
        {
            int priority = group.Action switch { "Pay" => 1, "Confirm" => 2, _ => 3 };
            string detail = group.DueOn is { } due ? $"Due {due:d MMM yyyy}" : "Buying group";
            actions.Add(new CustomerAction(priority, GroupActionLabel(group.Action, group.Name), detail,
                "/BuyingGroups/Details", group.Id, "Open buying group"));
        }
        // Stable ordering keeps the API's deadline order within each priority.
        return [.. actions.OrderBy(a => a.Priority)];
    }

    public static string GroupActionLabel(string action, string name) => action switch
    {
        "Pay" => $"Pay for your order with {name}",
        "Confirm" => $"Confirm your commitment to {name}",
        "Vote" => $"Vote on offers for {name}",
        _ => $"Review {name}"
    };
}

public sealed record CustomerAction(int Priority, string Title, string Detail, string Page, Guid Id, string Link);
