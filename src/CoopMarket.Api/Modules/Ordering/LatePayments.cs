using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Marks invoices overdue from midnight in Ireland after their due day, and tells both sides. Safe to repeat.</summary>
internal sealed class LatePayments(OrderingDbContext db, ICommerceDirectory commerce, TimeProvider clock)
{
    private const int BatchSize = 200;

    /// <summary>When the seller is asked whether to put the buyer on hold.</summary>
    public const int DaysUntilHold = 7;

    /// <summary>When the buyer counts as a risk, until nothing is overdue any more.</summary>
    public const int DaysUntilRisk = 30;

    public async Task CheckAsync(CancellationToken token)
    {
        DateOnly today = Ireland.Today(clock), hold = today.AddDays(-DaysUntilHold);
        await RemindAsync(
            db.Invoices.Where(invoice => invoice.LateAfter < today && invoice.OverdueAtUtc == null), MarkOverdue, token);
        await RemindAsync(
            db.Invoices.Where(invoice => invoice.LateAfter <= hold && invoice.HoldSuggestedAtUtc == null), SuggestHold, token);
        await UpdateRiskAsync(null, null, token);
    }

    /// <summary>Marks buyers as a risk, or no longer. Without a seller and a buyer it checks everyone.</summary>
    public async Task UpdateRiskAsync(Guid? businessId, Guid? buyerId, CancellationToken token)
    {
        DateOnly today = Ireland.Today(clock), limit = today.AddDays(-DaysUntilRisk);
        DateTimeOffset now = clock.GetUtcNow();
        IQueryable<BuyerAccount> accounts = db.BuyerAccounts;
        if (businessId is not null)
            accounts = accounts.Where(account => account.BusinessId == businessId && account.BuyerId == buyerId);
        var open = db.Invoices.Where(Invoice.IsStillOpen).Where(invoice => !invoice.IsDisputed);
        var overdue = open.Where(invoice => invoice.LateAfter <= limit)
            .Select(invoice => new { invoice.BusinessId, invoice.BuyerId }).Distinct();
        var newlyAtRisk = from pair in overdue
                          join account in accounts on pair equals new { account.BusinessId, account.BuyerId }
                          where account.AtRiskSinceUtc == null
                          select account;
        await newlyAtRisk.ExecuteUpdateAsync(update => update.SetProperty(account => account.AtRiskSinceUtc, now), token);
        await accounts.Where(account => account.AtRiskSinceUtc != null && !open.Any(invoice =>
                invoice.BusinessId == account.BusinessId && invoice.BuyerId == account.BuyerId && invoice.LateAfter < today))
            .ExecuteUpdateAsync(update => update.SetProperty(account => account.AtRiskSinceUtc, (DateTimeOffset?)null), token);
    }

    internal static string Fit(string text, int limit = Alert.TitleMaxLength) =>
        text.Length <= limit ? text : text[..(limit - 1)] + "…";

    private async Task RemindAsync(
        IQueryable<Invoice> late, Func<Order, Guid?, bool> remind, CancellationToken token)
    {
        Guid[] ids = await late.Where(Invoice.IsStillOpen).Where(invoice => !invoice.IsDisputed)
            .OrderBy(invoice => invoice.LateAfter).ThenBy(invoice => invoice.OrderId)
            .Select(invoice => invoice.OrderId).Take(BatchSize).ToArrayAsync(token);
        if (ids.Length == 0)
            return;
        Guid[] businessIds = await db.Orders.Where(order => ids.Contains(order.Id)).Select(order => order.BusinessId).Distinct()
            .ToArrayAsync(token);
        Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync(businessIds, token);
        foreach (Guid id in ids)
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
                // It may have been paid, or another copy of the API may have done this, since the search.
                if (await db.LockForJobAsync(id, OrderJob.Reminder, token) is not { Invoice: { IsOpen: true, IsDisputed: false } } order)
                    return;
                if (!remind(order, owners.TryGetValue(order.BusinessId, out Guid owner) ? owner : null))
                    return;
                await db.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
            });
    }

    private bool MarkOverdue(Order order, Guid? owner)
    {
        Invoice invoice = order.Invoice;
        if (invoice.OverdueAtUtc is not null)
            return false;
        DateTimeOffset now = clock.GetUtcNow();
        invoice.OverdueAtUtc = now;
        invoice.Settle(Ireland.Today(clock));
        string left = InvoiceDocument.Money(invoice.Balance), number = InvoiceDocument.Number(invoice);
        Tell(order.BuyerId, order, AlertKind.PaymentOverdue, now, $"Your payment to {order.Seller.Name} is overdue: {left} for {number}");
        if (owner.HasValue)
            Tell(owner.Value, order, AlertKind.PaymentOverdue, now, $"{order.Buyer.Name} has yet to pay {left} for {number}, which is overdue");
        return true;
    }

    private bool SuggestHold(Order order, Guid? owner)
    {
        Invoice invoice = order.Invoice;
        if (invoice.HoldSuggestedAtUtc is not null)
            return false;
        DateTimeOffset now = clock.GetUtcNow();
        invoice.HoldSuggestedAtUtc = now;
        invoice.Settle(Ireland.Today(clock));
        if (owner.HasValue)
            Tell(owner.Value, order, AlertKind.HoldSuggested, now,
                $"{order.Buyer.Name} is a week late with {InvoiceDocument.Money(invoice.Balance)} for {InvoiceDocument.Number(invoice)}. Consider putting this buyer on hold");
        return true;
    }

    private void Tell(Guid memberId, Order order, AlertKind kind, DateTimeOffset now, string text) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId, Kind = kind, SubjectId = order.Id, Title = Fit(text), CreatedAtUtc = now
        });
}
