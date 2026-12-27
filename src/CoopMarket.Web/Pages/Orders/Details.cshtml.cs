using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Shows an order and its invoice to the buyer and the seller, also while they are suspended.</summary>
[Authorize]
public sealed class DetailsModel(CoopMarketApiClient api) : PageModel
{
    public OrderDto? Order { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        Order = result.Value;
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
}
