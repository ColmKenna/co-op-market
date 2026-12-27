using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Lists the orders that a member placed or received, in every role and also while they are suspended.</summary>
/// <param name="isReceived">Whether these are the orders that they received.</param>
[Authorize]
public abstract class OrderListModel(
    CoopMarketApiClient api, ActiveCommerceSession commerceSession, TimeProvider clock, bool isReceived) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public OrderStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public InvoiceStatus? Invoice { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;

    public bool IsReceived { get; } = isReceived;

    /// <summary>Null when they can't be shown.</summary>
    public OrderPageDto? Orders { get; private set; }

    /// <summary>Whether the member is acting as someone who also sells, and so has two lists.</summary>
    public bool IsSeller { get; private set; }

    public DateOnly Today { get; } = IrishTime.Today(clock);

    public bool IsFiltered =>
        !string.IsNullOrWhiteSpace(Search) || Status is not null || Invoice is not null || From is not null || To is not null;

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        Number = PageNumberClamp.Clamp(Number);
        IsSeller = (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole is
            CommerceRole.Wholesaler or CommerceRole.Retailer;
        // The filters that couldn't be read are marked, and the list waits until they are corrected.
        if (!ModelState.IsValid)
            return Page();
        ApiResult<OrderPageDto> result = await api.GetOrdersAsync(
            new OrderFilter(IsReceived, Search?.Trim(), Status, Invoice, From, To), Number, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        ModelState.AddErrors(result);
        Orders = result.Value;
        return Page();
    }

    /// <returns>How many invoices have this status, or null when that isn't known.</returns>
    public int? CountOf(InvoiceStatus status) =>
        Orders?.InvoiceCounts?.FirstOrDefault(count => count.Status == status)?.Count;

    /// <summary>The filters as they are, for a link to another page of the list.</summary>
    public Dictionary<string, string> LinkTo(int number)
    {
        Dictionary<string, string?> values = new()
        {
            [nameof(Search)] = Search, [nameof(Status)] = Status?.ToString(), [nameof(Invoice)] = Invoice?.ToString(),
            [nameof(From)] = From is { } from ? IrishTime.ToHtmlDate(from) : null,
            [nameof(To)] = To is { } to ? IrishTime.ToHtmlDate(to) : null, [nameof(Number)] = $"{number}"
        };
        return values.Where(value => !string.IsNullOrEmpty(value.Value)).ToDictionary(value => value.Key, value => value.Value!);
    }
}

/// <summary>What the member ordered.</summary>
public sealed class IndexModel(CoopMarketApiClient api, ActiveCommerceSession commerceSession, TimeProvider clock)
    : OrderListModel(api, commerceSession, clock, isReceived: false);

/// <summary>What others ordered from the member.</summary>
public sealed class ReceivedModel(CoopMarketApiClient api, ActiveCommerceSession commerceSession, TimeProvider clock)
    : OrderListModel(api, commerceSession, clock, isReceived: true);
