using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Shows an order and its invoice to the buyer and the seller, also while they are suspended.</summary>
[Authorize]
public sealed partial class DetailsModel(CoopMarketApiClient api, TimeProvider clock) : PageModel
{
    public OrderDto? Order { get; private set; }

    public DateOnly Today { get; } = IrishTime.Today(clock);

    /// <summary>Whether the seller chose something that the API refused.</summary>
    public bool WasRefused { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        Order = result.Value;
        InitializeFormState();
        return result.Status switch
        {
            HttpStatusCode.NotFound => NotFound(),
            HttpStatusCode.Forbidden => Forbid(),
            _ => Page()
        };
    }

    public Task<IActionResult> OnGetInvoiceAsync(Guid id, CancellationToken token) =>
        DownloadAsync(id, api.GetInvoiceAsync(id, token), "invoice.pdf", token);

    public Task<IActionResult> OnGetCreditNoteAsync(Guid id, Guid noteId, CancellationToken token) =>
        DownloadAsync(id, api.GetCreditNoteAsync(id, noteId, token), "credit-note.pdf", token);

    private async Task<IActionResult> DownloadAsync(
        Guid id, Task<StreamedResponse> asked, string fallbackName, CancellationToken token)
    {
        StreamedResponse document = await asked;
        Response.RegisterForDispose(document);
        if (document.Content is { } content)
        {
            Response.Headers.CacheControl = "no-store";
            return File(content, "application/pdf", document.FileName ?? fallbackName);
        }

        // The page itself says what is wrong when it can't be shown either.
        return await OnGetAsync(id, token);
    }

    private Task<IActionResult> MoveAsync(Guid id, OrderProgressInput input, string message, CancellationToken token) =>
        SaveAsync(id, () => api.MoveOrderAsync(id, input, token), message, token);

    private async Task<IActionResult> SaveAsync(Guid id, Func<Task<ApiResult<Done>>> save, string message, CancellationToken token)
    {
        if (!ModelState.IsValid)
        {
            // An amount that isn't a number, for example. The page marks it.
            WasRefused = true;
            return await OnGetAsync(id, token);
        }

        ApiResult<Done> result = await save();
        return await this.FinishOrderMutationAsync(
            result,
            onSuccess: () =>
            {
                TempData["StatusMessage"] = message;
                return RedirectToPage(new { id });
            },
            reloadAsync: () => OnGetAsync(id, token),
            fallbackErrorMessage: "Unable to save that. Please try again.",
            onRefused: () => WasRefused = true,
            onConflict: ResetIdempotencyTokens);
    }

    private void InitializeFormState()
    {
        if (Order is { Status: OrderStatus.Dispatched } sent && !WasRefused)
            (ExpectedOn, Courier, Tracking) = (sent.ExpectedOn is { } day ? IrishTime.ToHtmlDate(day) : null, sent.Courier, sent.Tracking);
        if (PaymentId == Guid.Empty)
            (PaymentId, Amount, PaidOn) = (Guid.NewGuid(), Order?.Invoice.Balance, IrishTime.ToHtmlDate(Today));
        if (NoteId == Guid.Empty)
            NoteId = Guid.NewGuid();
        if (MessageId == Guid.Empty)
            MessageId = Guid.NewGuid();
        if (RatingId == Guid.Empty)
            RatingId = Guid.NewGuid();
    }

    private void ResetIdempotencyTokens() =>
        (PaymentId, NoteId, MessageId, RatingId) = (Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty);
}
