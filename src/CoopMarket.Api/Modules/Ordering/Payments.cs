using System.Globalization;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

/// <param name="PaidOn">As yyyy-MM-dd.</param>
/// <param name="Notes">Only for the seller.</param>
internal sealed record PaymentInput(decimal? Amount, string? PaidOn, PaymentMethod Method, string? Reference, string? Notes)
{
    /// <param name="today">Today in Ireland.</param>
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        Dictionary<string, string[]> errors = [];
        SettlementRules.CheckAmount(errors, Amount);
        if (!DateRangeParser.TryParseIsoDate(PaidOn, out DateOnly day) || day > today || day.Year < 2000)
            errors["paidOn"] = ["Enter the day you were paid. It can't be in the future."];
        SettlementRules.CheckLength(errors, "reference", Reference, Payment.ReferenceLimit);
        SettlementRules.CheckLength(errors, "notes", Notes, Payment.NotesLimit);
        return errors;
    }
}

internal sealed record UndoInput(string? Reason)
{
    public Dictionary<string, string[]> Validate() =>
        SettlementRules.CheckReason("undoReason", Reason, "Say why you undo this payment.", Payment.ReasonLimit);
}

internal sealed record CreditNoteInput(decimal? Amount, string? Reason)
{
    public Dictionary<string, string[]> Validate()
    {
        Dictionary<string, string[]> errors =
            SettlementRules.CheckReason("creditReason", Reason, "Tell the buyer what this is for.", CreditNote.ReasonLimit);
        SettlementRules.CheckAmount(errors, Amount, "creditAmount");
        return errors;
    }
}

internal static class SettlementRules
{
    public static void CheckAmount(Dictionary<string, string[]> errors, decimal? amount, string key = "amount")
    {
        if (amount is not > 0 || decimal.Round(amount.Value, 2) != amount)
            errors[key] = ["Enter an amount in euro above 0, with at most two decimal places."];
    }

    public static void CheckLength(Dictionary<string, string[]> errors, string key, string? value, int limit)
    {
        if (value?.Trim().ReplaceLineEndings("\n").Length > limit)
            errors[key] = [$"Use at most {limit} characters."];
    }

    public static Dictionary<string, string[]> CheckReason(string key, string? reason, string message, int limit)
    {
        Dictionary<string, string[]> errors = [];
        if (string.IsNullOrWhiteSpace(reason))
            errors[key] = [message];
        CheckLength(errors, key, reason, limit);
        return errors;
    }
}

internal enum SettlementResult
{
    /// <summary>Also the answer when the same was sent before.</summary>
    Done,
    NotFound,

    /// <summary>It is more than what is left of the invoice.</summary>
    TooMuch,

    /// <summary>It is too late to undo it, or something else was sent from the same form before.</summary>
    NotNow
}

/// <summary>Lets a seller say what was paid, and take back some or all of an invoice.</summary>
internal sealed class Payments(
    OrderingDbContext db, ICommerceDirectory commerce, AlertSender<OrderingDbContext> alerts, LatePayments late, TimeProvider clock)
{
    public static readonly TimeSpan TimeToUndo = TimeSpan.FromHours(24);

    /// <param name="input">Validated.</param>
    public Task<SettlementResult> RecordAsync(
        Guid orderId, Guid paymentId, Guid memberId, PaymentInput input, CancellationToken token) =>
        ChangeAsync(orderId, memberId, order =>
        {
            decimal amount = input.Amount!.Value;
            DateOnly paidOn = DateOnly.ParseExact(input.PaidOn!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (order.Payments.SingleOrDefault(payment => payment.Id == paymentId) is { } known)
                // Going back in the browser and changing the amount must not look as if that was saved.
                return known.Amount == amount && known.PaidOn == paidOn && known.UndoneAtUtc is null
                    ? SettlementResult.Done
                    : SettlementResult.NotNow;
            if (!order.Invoice.IsOpen || amount > order.Invoice.Balance)
                return SettlementResult.TooMuch;

            order.Payments.Add(new Payment
            {
                Id = paymentId, OrderId = order.Id, Amount = amount, Method = input.Method, PaidOn = paidOn,
                Reference = ContactRules.Clean(input.Reference), Notes = ContactRules.Clean(input.Notes)?.ReplaceLineEndings("\n"),
                RecordedAtUtc = clock.GetUtcNow()
            });
            order.Invoice.Paid += amount;
            order.Invoice.Settle(Ireland.Today(clock));
            string number = InvoiceDocument.Number(order.Invoice);
            bool isPaid = !order.Invoice.IsOpen;
            Tell(order, AlertKind.PaymentRecorded, $"{order.Seller.Name} received {InvoiceDocument.Money(amount)} from you. " + (isPaid
                ? $"{number} is paid in full"
                : $"{InvoiceDocument.Money(order.Invoice.Balance)} is left to pay on {number}"));
            if (isPaid)
                Send(order, DocumentKind.Receipt);
            return SettlementResult.Done;
        }, token);

    /// <param name="input">Validated.</param>
    public Task<SettlementResult> UndoAsync(
        Guid orderId, Guid paymentId, Guid memberId, UndoInput input, CancellationToken token) =>
        ChangeAsync(orderId, memberId, async order =>
        {
            DateTimeOffset now = clock.GetUtcNow();
            if (order.Payments.SingleOrDefault(payment => payment.Id == paymentId) is not { } payment)
                return SettlementResult.NotFound;
            if (payment.UndoneAtUtc is not null)
                return SettlementResult.Done;
            if (now - payment.RecordedAtUtc > TimeToUndo)
                return SettlementResult.NotNow;

            payment.UndoneAtUtc = now;
            payment.UndoReason = input.Reason!.Trim().ReplaceLineEndings("\n");
            order.Invoice.Paid -= payment.Amount;
            order.Invoice.Settle(Ireland.Today(clock));
            // The buyer shouldn't get a confirmation of a payment that wasn't one.
            await db.DocumentEmails.Where(email => email.OrderId == order.Id && email.Kind == DocumentKind.Receipt)
                .ExecuteDeleteAsync(token);
            Tell(order, AlertKind.PaymentUndone,
                $"{order.Seller.Name} took back that they received {InvoiceDocument.Money(payment.Amount)} for {InvoiceDocument.Number(order.Invoice)}. See why");
            return SettlementResult.Done;
        }, token);

    /// <param name="input">Validated.</param>
    public Task<SettlementResult> CreditAsync(
        Guid orderId, Guid noteId, Guid memberId, CreditNoteInput input, CancellationToken token) =>
        ChangeAsync(orderId, memberId, async order =>
        {
            if (order.CreditNotes.SingleOrDefault(note => note.Id == noteId) is { } known)
                return known.Total == input.Amount ? SettlementResult.Done : SettlementResult.NotNow;
            if (order.Invoice.Status == InvoiceStatus.Void || input.Amount > order.Total - order.Invoice.Credited)
                return SettlementResult.TooMuch;
            await CreditAsync(order, noteId, input.Amount!.Value, input.Reason!, null, token);
            Tell(order, AlertKind.CreditNoteIssued,
                $"{order.Seller.Name} gave you a credit note of {InvoiceDocument.Money(input.Amount.Value)} for {InvoiceDocument.Number(order.Invoice)}");
            return SettlementResult.Done;
        }, token);

    /// <summary>Takes back these lines, as part of the caller's transaction. The caller saves.</summary>
    /// <param name="order">Sold to a private customer, with its VAT, invoice and credit notes, and locked.</param>
    /// <param name="isAll">Whether nothing of the order is kept. Then delivery is taken back too.</param>
    public async Task CreditLinesAsync(Order order, IReadOnlyCollection<OrderLine> lines, bool isAll, string reason, CancellationToken token)
    {
        decimal left = order.Total - order.Invoice.Credited;
        VatShare[]? shares = isAll || order.Vats.Count == 0 ? null : CreditShares.ForLines(order, lines);
        decimal amount = isAll ? left : Math.Min(left, shares?.Sum(CreditShares.Gross) ?? lines.Sum(line => line.Total));
        if (amount > 0)
            await CreditAsync(order, Guid.NewGuid(), amount, reason, shares, token);
    }

    private async Task CreditAsync(
        Order order, Guid id, decimal amount, string reason, VatShare[]? shares, CancellationToken token)
    {
        bool wasOpen = order.Invoice.IsOpen;
        await AddCreditNoteAsync(order, id, amount, reason, shares, token);
        order.Invoice.Settle(Ireland.Today(clock));
        if (wasOpen && order.Invoice.Status == InvoiceStatus.Paid)
            Send(order, DocumentKind.Receipt);
    }

    /// <summary>Takes back everything that is left of an invoice, as part of the caller's transaction. The caller saves.</summary>
    /// <param name="order">With its VAT, invoice and credit notes, and locked.</param>
    public async Task VoidAsync(Order order, string reason, CancellationToken token)
    {
        if (order.Total > order.Invoice.Credited)
            await AddCreditNoteAsync(order, Guid.NewGuid(), order.Total - order.Invoice.Credited, reason, null, token);
        order.Invoice.Status = InvoiceStatus.Void;
        // Nobody should be asked to pay for it any more.
        await db.DocumentEmails.Where(email => email.OrderId == order.Id && email.Kind == DocumentKind.Invoice)
            .ExecuteDeleteAsync(token);
    }

    private async Task AddCreditNoteAsync(Order order, Guid id, decimal amount, string reason, VatShare[]? shares, CancellationToken token)
    {
        SellerLedger ledger = await db.SellerLedgers
            .FromSql($"SELECT * FROM [ordering].[SellerLedgers] WITH (UPDLOCK) WHERE [BusinessId] = {order.BusinessId}")
            .SingleAsync(token);
        shares ??= CreditShares.Divide(
            CreditShares.Of(order.Vats), CreditShares.Of(order.CreditNotes.SelectMany(note => note.Vats)), amount);
        order.CreditNotes.Add(new CreditNote
        {
            Id = id, OrderId = order.Id, BusinessId = order.BusinessId, Number = ++ledger.LastCreditNote,
            IssuedOn = Ireland.Today(clock), Total = amount, Reason = LatePayments.Fit(reason.Trim().ReplaceLineEndings("\n"), CreditNote.StoredReasonLimit),
            Vats = [.. shares.Select(share => new CreditNoteVat
            {
                OrderId = order.Id, CreditNoteId = id, Rate = share.Rate, Net = share.Net, Amount = share.Amount
            })]
        });
        order.Invoice.Credited += amount;
        Send(order, DocumentKind.CreditNote, id);
    }

    private Task<SettlementResult> ChangeAsync(
        Guid orderId, Guid memberId, Func<Order, SettlementResult> change, CancellationToken token) =>
        ChangeAsync(orderId, memberId, order => Task.FromResult(change(order)), token);

    private async Task<SettlementResult> ChangeAsync(
        Guid orderId, Guid memberId, Func<Order, Task<SettlementResult>> change, CancellationToken token)
    {
        if (await commerce.FindBusinessAsync(memberId, token) is not { } business)
            return SettlementResult.NotFound;
        SettlementResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
            if (await db.LockOrderAsync(orderId, sold => sold.BusinessId == business.Id, token) is not { } order)
                return SettlementResult.NotFound;
            SettlementResult changed = await change(order);
            if (changed != SettlementResult.Done)
                return changed;
            await db.SaveChangesAsync(token);
            await late.UpdateRiskAsync(order.BusinessId, order.BuyerId, token);
            await transaction.CommitAsync(token);
            return SettlementResult.Done;
        });
        if (result == SettlementResult.Done)
            await alerts.DeliverAsync(token);
        return result;
    }

    private void Tell(Order order, AlertKind kind, string text) => db.OutgoingAlerts.Add(new OutgoingAlert
    {
        MemberId = order.BuyerId, Kind = kind, SubjectId = order.Id, Title = LatePayments.Fit(text), CreatedAtUtc = clock.GetUtcNow()
    });

    private void Send(Order order, DocumentKind kind, Guid? noteId = null) => db.DocumentEmails.Add(new DocumentEmail
    {
        Id = Guid.NewGuid(), OrderId = order.Id, Kind = kind, CreditNoteId = noteId, DueAtUtc = clock.GetUtcNow()
    });
}
