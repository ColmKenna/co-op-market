using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>The only way to the cart: an icon in the top bar, with how many products are in it for the active role.</summary>
public sealed class CartLinkViewComponent(CoopMarketApiClient apiClient, ActiveCommerceSession commerceSession, CartCount count) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(bool isCurrent)
    {
        if (UserClaimsPrincipal.FindFirstValue("nickname") is not { Length: > 0 } ||
            (await commerceSession.GetAsync(HttpContext, HttpContext.RequestAborted))?.ActiveRole is not { } role)
            return Content("");

        return View(new CartLink(await count.GetAsync(apiClient, role), isCurrent));
    }
}

/// <param name="Count">Null when the API didn't say.</param>
public sealed record CartLink(int? Count, bool IsCurrent);
