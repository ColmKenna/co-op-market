using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>The only way to the cart: an icon in the top bar, with how many products are in it for the active role.</summary>
public sealed class CartLinkViewComponent(CoopMarketApiClient apiClient, ActiveCommerceSession commerceSession) : ViewComponent
{
    /// <summary>Every page waits for the count, so a slow API must not hold it up for long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    public async Task<IViewComponentResult> InvokeAsync(bool isCurrent)
    {
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 } ||
            (await commerceSession.GetAsync(HttpContext, HttpContext.RequestAborted))?.ActiveRole is null)
            return Content("");

        return View(new CartLink(await CountAsync(), isCurrent));
    }

    private async Task<int?> CountAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        timeout.CancelAfter(Patience);
        try
        {
            return (await apiClient.CountCartAsync(timeout.Token)).Value?.Count;
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <param name="Count">Null when the API didn't say.</param>
public sealed record CartLink(int? Count, bool IsCurrent);
