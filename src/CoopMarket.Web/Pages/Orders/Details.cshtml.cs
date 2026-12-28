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

    /// <summary>Chosen here, so that sending the form twice records one payment.</summary>
    [BindProperty] public Guid PaymentId { get; set; }

    [BindProperty] public decimal? Amount { get; set; }
    [BindProperty] public string? PaidOn { get; set; }
    [BindProperty] public PaymentMethod Method { get; set; }
    [BindProperty] public string? Reference { get; set; }
    [BindProperty] public string? Notes { get; set; }

    /// <summary>The payment to undo.</summary>
    [BindProperty] public Guid UndoId { get; set; }

    [BindProperty] public string? UndoReason { get; set; }

    /// <summary>Chosen here, so that sending the form twice makes one credit note.</summary>
    [BindProperty] public Guid NoteId { get; set; }

    [BindProperty] public decimal? CreditAmount { get; set; }
    [BindProperty] public string? CreditReason { get; set; }

    /// <summary>Chosen here, so that sending the form twice writes one message.</summary>
    [BindProperty] public Guid MessageId { get; set; }

    [BindProperty] public string? Message { get; set; }

    /// <summary>Chosen here, so that sending the form twice rates once.</summary>
    [BindProperty] public Guid RatingId { get; set; }

    [BindProperty] public int? Stars { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public RatingTopic[] Topics { get; set; } = [];

    public DateOnly Today { get; } = IrishTime.Today(clock);

    /// <summary>Whether the seller chose something that the API refused.</summary>
    public bool WasRefused { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        Order = result.Value;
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

    public Task<IActionResult> OnPostPrepareAsync(Guid id, CancellationToken token) =>
        MoveAsync(id, new OrderProgressInput(OrderStatus.Processing), "The buyer knows that you are preparing the order.", token);

    public Task<IActionResult> OnPostSendAsync(Guid id, CancellationToken token) =>
        MoveAsync(
            id, new OrderProgressInput(OrderStatus.Dispatched, ExpectedOn, Courier, Tracking), "Saved. The buyer can see it on their order.",
            token);

    public Task<IActionResult> OnPostDeliverAsync(Guid id, CancellationToken token) =>
        MoveAsync(id, new OrderProgressInput(OrderStatus.Delivered), "Saved. The buyer has 14 days to say that something is wrong. After that, the order completes by itself.", token);

    public Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken token) =>
        MoveAsync(
            id, new OrderProgressInput(OrderStatus.Cancelled, Reason: Reason),
            "The order is cancelled, its invoice is void, and the products are for sale again.", token);

    public Task<IActionResult> OnPostPayAsync(Guid id, CancellationToken token) =>
        SaveAsync(
            id, () => api.RecordPaymentAsync(id, PaymentId, new PaymentInput(Amount, PaidOn, Method, Reference, Notes), token),
            "The payment is recorded, and the buyer knows.", token);

    public Task<IActionResult> OnPostUndoAsync(Guid id, CancellationToken token) =>
        SaveAsync(
            id, () => api.UndoPaymentAsync(id, UndoId, UndoReason, token), "The payment is undone, and the buyer sees your reason.", token);

    public Task<IActionResult> OnPostCreditAsync(Guid id, CancellationToken token) =>
        SaveAsync(
            id, () => api.GiveCreditNoteAsync(id, NoteId, CreditAmount, CreditReason, token),
            "The buyer gets the credit note by email.", token);

    public Task<IActionResult> OnPostReceivedAsync(Guid id, CancellationToken token) =>
        SaveAsync(id, () => api.ConfirmReceiptAsync(id, token), "Thank you. The order is complete.", token);

    public Task<IActionResult> OnPostWriteAsync(Guid id, CancellationToken token) =>
        SaveAsync(
            id, () => api.WriteAboutDisputeAsync(id, MessageId, Message, token), "Your message is sent.", token);

    public Task<IActionResult> OnPostSettledAsync(Guid id, CancellationToken token) =>
        SaveAsync(id, () => api.CloseDisputeAsync(id, token), "The dispute is closed, and the order is complete.", token);

    public Task<IActionResult> OnPostRateAsync(Guid id, CancellationToken token) =>
        SaveAsync(
            id, () => api.RateAsync(id, RatingId, Stars, Text, Topics, token), "Thank you. Your rating is published without your name.",
            token);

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
        if (result.Status is HttpStatusCode.Conflict)
        {
            // What was filled in is about how the order was before.
            ModelState.Clear();
            (PaymentId, NoteId, MessageId, RatingId) = (Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty);
        }

        if (!ModelState.AddErrors(result))
            ModelState.AddModelError("", result.Status == HttpStatusCode.Conflict
                ? "The order changed in the meantime. Here is how it stands now."
                : "Unable to save that. Please try again.");
        return await OnGetAsync(id, token);
    }
}
