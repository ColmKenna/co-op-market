using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

/// <summary>Sums up what changed while a cart was expired. Without changes, the buyer goes straight on to the cart.</summary>
[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class CartChangesModel(CoopMarketApiClient api) : PageModel
{
    public CartLineDto[] Prices { get; private set; } = [];

    /// <summary>Those that can be bought in another quantity.</summary>
    public CartLineDto[] Quantities { get; private set; } = [];

    public CartLineDto[] Unavailable { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var result = await api.GetCartAsync(token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        CartLineDto[] lines = [.. result.Value?.Sellers.SelectMany(seller => seller.Lines) ?? []];
        Unavailable = [.. lines.Where(line => line.Problem is CartProblem.Withdrawn or CartProblem.SoldOut)];
        Quantities = [.. lines.Where(line => line.Problem is CartProblem.ShortStock or CartProblem.BelowMinimum)];
        Prices = [.. lines.Except(Unavailable).Where(line => line.PriceSeen is not null)];
        return result.Value is { IsExpired: false } && Unavailable.Length + Quantities.Length + Prices.Length > 0
            ? Page()
            : RedirectToPage("/Cart");
    }
}
