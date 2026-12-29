using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

internal static class OrderPageExtensions
{
    private const string ConflictFallbackMessage = "The order changed in the meantime. Here is how it stands now.";

    /// <summary>Loads an order that belongs to the signed-in buyer, returning 403 or 404 when it cannot be shown.</summary>
    public static async Task<(OrderDto? Order, IActionResult? Failure)> LoadOwnedOrderAsync(
        this PageModel page, CoopMarketApiClient api, Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return (null, page.Forbid());
        if (result.Status == HttpStatusCode.NotFound || result.Value is { IsYours: false })
            return (null, page.NotFound());
        return (result.Value, null);
    }

    /// <summary>Handles an order POST mutation, preserving 403/404 status results and resetting stale state on 409.</summary>
    public static async Task<IActionResult> FinishOrderMutationAsync(
        this PageModel page,
        ApiResult<Done> result,
        Func<IActionResult> onSuccess,
        Func<Task<IActionResult>> reloadAsync,
        string fallbackErrorMessage,
        Action? onRefused = null,
        Action? onConflict = null)
    {
        if (result.Value is not null)
            return onSuccess();
        if (result.Status == HttpStatusCode.NotFound)
            return page.NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return page.Forbid();

        onRefused?.Invoke();
        if (result.Status == HttpStatusCode.Conflict)
        {
            // What was filled in is about how the order was before.
            page.ModelState.Clear();
            onConflict?.Invoke();
        }

        if (!page.ModelState.AddErrors(result))
            page.ModelState.AddModelError("", result.Status == HttpStatusCode.Conflict
                ? ConflictFallbackMessage
                : fallbackErrorMessage);
        return await reloadAsync();
    }
}
