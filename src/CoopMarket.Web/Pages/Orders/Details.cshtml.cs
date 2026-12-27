using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Shows an order and its invoice to the buyer and the seller, also while they are suspended.</summary>
[Authorize]
public sealed class DetailsModel(CoopMarketApiClient api, TimeProvider clock) : PageModel
{
    public OrderDto? Order { get; private set; }

    [BindProperty] public string? ExpectedOn { get; set; }
    [BindProperty] public string? Courier { get; set; }
    [BindProperty] public string? Tracking { get; set; }
    [BindProperty] public string? Reason { get; set; }

    public DateOnly Today { get; } = IrishTime.Today(clock);

    /// <summary>Whether the seller chose something that the API refused.</summary>
    public bool WasRefused { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        Order = result.Value;
        if (Order is { Status: OrderStatus.Dispatched } sent && !WasRefused)
            (ExpectedOn, Courier, Tracking) = (sent.ExpectedOn is { } day ? IrishTime.ToHtmlDate(day) : null, sent.Courier, sent.Tracking);
        return result.Status switch
        {
            HttpStatusCode.NotFound => NotFound(),
            HttpStatusCode.Forbidden => Forbid(),
            _ => Page()
        };
    }

    public async Task<IActionResult> OnGetInvoiceAsync(Guid id, CancellationToken token)
    {
        StreamedResponse invoice = await api.GetInvoiceAsync(id, token);
        Response.RegisterForDispose(invoice);
        if (invoice.Content is { } content)
        {
            Response.Headers.CacheControl = "no-store";
            return File(content, "application/pdf", invoice.FileName ?? "invoice.pdf");
        }

        // The page itself says what is wrong when it can't be shown either.
        return await OnGetAsync(id, token);
    }

    public Task<IActionResult> OnPostPrepareAsync(Guid id, CancellationToken token) =>
        MoveAsync(id, new OrderProgressInput(OrderStatus.Processing), "The buyer knows that you are preparing the order.", token);

    public Task<IActionResult> OnPostSendAsync(Guid id, CancellationToken token) =>
        MoveAsync(
            id, new OrderProgressInput(OrderStatus.Dispatched, ExpectedOn, Courier, Tracking), "Saved. The buyer can see it on their order.",
            token);

    public Task<IActionResult> OnPostDeliverAsync(Guid id, CancellationToken token) =>
        MoveAsync(id, new OrderProgressInput(OrderStatus.Delivered), "The order is finished on your side.", token);

    public Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken token) =>
        MoveAsync(
            id, new OrderProgressInput(OrderStatus.Cancelled, Reason: Reason),
            "The order is cancelled, its invoice is void, and the products are for sale again.", token);

    private async Task<IActionResult> MoveAsync(Guid id, OrderProgressInput input, string message, CancellationToken token)
    {
        ApiResult<Done> result = await api.MoveOrderAsync(id, input, token);
        if (result.Value is not null)
        {
            TempData["StatusMessage"] = message;
            return RedirectToPage(new { id });
        }

        if (result.Status is HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status is HttpStatusCode.Forbidden)
            return Forbid();
        WasRefused = true;
        if (!ModelState.AddErrors(result))
            ModelState.AddModelError("", result.Status == HttpStatusCode.Conflict
                ? "The order changed in the meantime. Here is how it stands now."
                : "Unable to save that. Please try again.");
        return await OnGetAsync(id, token);
    }
}
