using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Pages.Orders;

public sealed partial class DetailsModel
{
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
}
