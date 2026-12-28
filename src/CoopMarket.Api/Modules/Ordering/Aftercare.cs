using System.Globalization;
using System.Linq.Expressions;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

internal enum AftercareResult
{
    /// <summary>Also the answer when the same was sent before.</summary>
    Done,
    NotFound,

    /// <summary>The order doesn't allow it, or not any more.</summary>
    NotNow
}

/// <summary>What happens after an order was sent: the buyer confirms it, disputes it, or changes their mind.</summary>
internal sealed class Aftercare(
    OrderingDbContext db, ICommerceDirectory commerce, ICatalogueDirectory catalogue, Payments payments, LatePayments late,
    AlertSender<OrderingDbContext> alerts, TimeProvider clock)
{
    private const int BatchSize = 200;

    /// <summary>A dispute closes by itself when nobody wrote for so long.</summary>
    public const int DaysOfSilence = 30;

    /// <summary>How long before that both sides are warned.</summary>
    public const int DaysOfWarning = 7;

    private DateOnly Today => Ireland.Today(clock);

    public Task<AftercareResult> ConfirmAsync(Guid orderId, Guid memberId, CancellationToken token) =>
        ChangeAsync(orderId, order => order.BuyerId == memberId, async (order, _) =>
        {
            if (order.Status == OrderStatus.Completed)
                return AftercareResult.Done;
            if (!order.CanConfirm)
                return AftercareResult.NotNow;
            await TellSellerAsync(order, AlertKind.ReceiptConfirmed, $"{order.Buyer.Name} confirmed that order {order.Number} arrived", token);
            await CompleteAsync(order, token);
            return AftercareResult.Done;
        }, token);

    /// <summary>Writes to the other side. The buyer's first message opens the dispute.</summary>
    /// <param name="text">Validated.</param>
    public async Task<AftercareResult> WriteAsync(
        Guid orderId, Guid messageId, Guid memberId, string text, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        return await ChangeAsync(orderId, order => order.BuyerId == memberId || order.BusinessId == businessId, async (order, _) =>
        {
            bool isBuyer = order.BuyerId == memberId;
            text = text.Trim().ReplaceLineEndings("\n");
            if (order.Dispute?.Messages.SingleOrDefault(message => message.Id == messageId) is { } known)
                return known.Text == text && known.IsFromBuyer == isBuyer ? AftercareResult.Done : AftercareResult.NotNow;
            bool isFirst = order.Dispute is null;
            if (isFirst ? !isBuyer || !order.CanDispute : !order.Dispute!.IsOpen)
                return AftercareResult.NotNow;

            DateTimeOffset now = clock.GetUtcNow();
            Dispute dispute = order.Dispute ??= new Dispute { OrderId = order.Id, OpenedAtUtc = now };
            dispute.LastMessageAtUtc = now;
            dispute.WarnedAtUtc = null;
            dispute.Messages.Add(new DisputeMessage
            {
                Id = messageId, OrderId = order.Id, IsFromBuyer = isBuyer, Text = text, SentAtUtc = now
            });
            if (isFirst)
            {
                order.Invoice.IsDisputed = true;
                order.Invoice.Settle(Today);
            }

            if (!isBuyer)
                Tell(order.BuyerId, order, AlertKind.DisputeMessage, $"{order.Seller.Name} wrote to you about order {order.Number}");
            else if (isFirst)
                await TellSellerAsync(order, AlertKind.DisputeRaised, $"{order.Buyer.Name} says that something is wrong with order {order.Number}. Please answer", token);
            else
                await TellSellerAsync(order, AlertKind.DisputeMessage, $"{order.Buyer.Name} wrote to you about order {order.Number}", token);
            return AftercareResult.Done;
        }, token);
    }

    public Task<AftercareResult> CloseAsync(Guid orderId, Guid memberId, CancellationToken token) =>
        ChangeAsync(orderId, order => order.BuyerId == memberId, async (order, _) =>
        {
            if (order.Dispute is not { } dispute)
                return AftercareResult.NotNow;
            if (!dispute.IsOpen)
                return AftercareResult.Done;
            await CloseAsync(order, dispute, isByBuyer: true, token);
            await TellSellerAsync(order, AlertKind.DisputeClosed, $"{order.Buyer.Name} says that the problem with order {order.Number} is settled", token);
            return AftercareResult.Done;
        }, token);

    /// <param name="positions">The lines that the buyer doesn't want any more. At least one.</param>
    public Task<AftercareResult> WithdrawAsync(
        Guid orderId, Guid withdrawalId, Guid memberId, int[] positions, CancellationToken token) =>
        ChangeAsync(orderId, order => order.BuyerId == memberId, async (order, transaction) =>
        {
            if (order.Withdrawals.Any(existing => existing.Id == withdrawalId))
                return order.Lines.Where(line => line.WithdrawalId == withdrawalId).Select(line => line.Position)
                    .ToHashSet().SetEquals(positions) ? AftercareResult.Done : AftercareResult.NotNow;
            OrderLine[] lines = [.. order.Lines.Where(line => positions.Contains(line.Position))];
            if (!order.CanWithdraw(Today) || lines.Length != positions.Distinct().Count() || !lines.All(line => line.CanWithdraw))
                return AftercareResult.NotNow;

            DateTimeOffset now = clock.GetUtcNow();
            order.Withdrawals.Add(new Withdrawal { Id = withdrawalId, OrderId = order.Id, AtUtc = now });
            foreach (OrderLine line in lines)
                line.WithdrawalId = withdrawalId;
            bool isAll = order.Lines.All(line => line.WithdrawalId is not null);
            bool isUnsent = order.Status is OrderStatus.Placed or OrderStatus.Processing;
            const string reason = "The buyer changed their mind.";
            if (isAll && isUnsent)
            {
                order.Status = OrderStatus.Cancelled;
                order.Steps.Add(new OrderStep { OrderId = order.Id, Status = OrderStatus.Cancelled, AtUtc = now });
                order.CancelReason = reason;
                await payments.VoidAsync(order, reason, token);
            }
            else
            {
                await payments.CreditLinesAsync(order, lines, isAll, $"{reason} It is about: {string.Join(", ", lines.Select(line => line.Name))}", token);
            }

            if (isUnsent)
                await catalogue.ReleaseAsync(
                    transaction.GetDbTransaction(), lines.ToDictionary(line => line.ProductId, line => line.Quantity), hasLeft: false,
                    token);
            db.DocumentEmails.Add(new DocumentEmail
            {
                Id = Guid.NewGuid(), OrderId = order.Id, Kind = DocumentKind.Withdrawal, WithdrawalId = withdrawalId, DueAtUtc = now
            });
            await TellSellerAsync(order, AlertKind.PurchaseWithdrawn, isAll
                ? $"{order.Buyer.Name} changed their mind about order {order.Number}. See what to do"
                : $"{order.Buyer.Name} changed their mind about a part of order {order.Number}. See what to do", token);
            return AftercareResult.Done;
        }, token);

    /// <summary>Completes orders that nobody objected to, and closes disputes that nobody writes about. Safe to repeat.</summary>
    public async Task CheckAsync(CancellationToken token)
    {
        DateOnly today = Today, lastDay = today.AddDays(-Order.DaysAfterDelivery);
        var quiet = await db.Orders
            .Where(order => order.Status == OrderStatus.Delivered && order.DeliveredOn < lastDay &&
                            (order.Dispute == null || order.Dispute.ClosedAtUtc != null))
            .OrderBy(order => order.DeliveredOn).ThenBy(order => order.Id)
            .Select(order => new { order.Id, order.BusinessId }).Take(BatchSize).ToArrayAsync(token);

        // Whole days in Ireland, so that the page can name the day.
        DateTimeOffset warnBefore = Ireland.StartOf(today.AddDays(1 + DaysOfWarning - DaysOfSilence));
        DateTimeOffset closeBefore = Ireland.StartOf(today.AddDays(1 - DaysOfSilence));
        DateTimeOffset warnedBefore = Ireland.StartOf(today.AddDays(1 - DaysOfWarning));
        var silent = await db.Set<Dispute>()
            .Where(dispute => dispute.ClosedAtUtc == null &&
                              ((dispute.WarnedAtUtc == null && dispute.LastMessageAtUtc < warnBefore) ||
                               (dispute.WarnedAtUtc < warnedBefore && dispute.LastMessageAtUtc < closeBefore)))
            .OrderBy(dispute => dispute.LastMessageAtUtc).ThenBy(dispute => dispute.OrderId)
            .Take(BatchSize).Join(db.Orders, d => d.OrderId, o => o.Id, (d, o) => new { o.Id, o.BusinessId })
            .ToArrayAsync(token);
        if (quiet.Length == 0 && silent.Length == 0)
            return;

        var owners = await commerce.FindOwnersAsync([.. quiet.Concat(silent).Select(row => row.BusinessId).Distinct()], token);
        foreach (var row in quiet)
            await ChangeAsync(row.Id, _ => true, async (order, _) =>
            {
                if (order.Dispute is { IsOpen: true })
                    return AftercareResult.NotNow;
                await CompleteAsync(order, token, owners);
                return AftercareResult.Done;
            }, token, OrderJob.Completion);

        foreach (var row in silent)
            await ChangeAsync(row.Id, _ => true, async (order, _) =>
            {
                // Someone may have written since the search.
                if (order.Dispute is not { IsOpen: true } dispute || dispute.LastMessageAtUtc >= warnBefore)
                    return AftercareResult.NotNow;
                if (dispute.WarnedAtUtc is null)
                {
                    dispute.WarnedAtUtc = clock.GetUtcNow();
                    await TellBothAsync(order, AlertKind.DisputeClosing,
                        $"The dispute about order {order.Number} closes in {DaysOfWarning} days, unless one of you writes", token, owners);
                    return AftercareResult.Done;
                }

                if (dispute.WarnedAtUtc >= warnedBefore || dispute.LastMessageAtUtc >= closeBefore)
                    return AftercareResult.NotNow;
                await CloseAsync(order, dispute, isByBuyer: false, token, owners);
                await TellBothAsync(order, AlertKind.DisputeClosed,
                    $"The dispute about order {order.Number} closed, because nobody wrote for {DaysOfSilence} days", token, owners);
                return AftercareResult.Done;
            }, token, OrderJob.Dispute);
        await alerts.DrainAsync(token);
    }

    /// <summary>Finishes the order, and asks both sides how it went.</summary>
    private async Task CompleteAsync(Order order, CancellationToken token, Dictionary<Guid, Guid>? owners = null)
    {
        order.Complete(clock.GetUtcNow(), Today);
        string until = Today.AddDays(Rating.DaysToRate).ToString("d MMMM", CultureInfo.InvariantCulture);
        Tell(order.BuyerId, order, AlertKind.RatingAsked,
            $"Order {order.Number} is complete. You can rate {order.Seller.Name} until {until}");
        await TellSellerAsync(order, AlertKind.RatingAsked,
            $"Order {order.Number} is complete. You can rate {order.Buyer.Name} until {until}", token, owners);
    }

    private async Task CloseAsync(Order order, Dispute dispute, bool isByBuyer, CancellationToken token, Dictionary<Guid, Guid>? owners = null)
    {
        DateTimeOffset now = clock.GetUtcNow();
        dispute.ClosedAtUtc = now;
        dispute.IsClosedByBuyer = isByBuyer;
        await CompleteAsync(order, token, owners);
        order.Invoice.EndDispute(Ireland.Day(dispute.OpenedAtUtc), Today);
    }

    private async Task<AftercareResult> ChangeAsync(
        Guid orderId, Expression<Func<Order, bool>> isAllowed, Func<Order, IDbContextTransaction, Task<AftercareResult>> change,
        CancellationToken token, OrderJob? job = null)
    {
        AftercareResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
            var order = job.HasValue
                ? await db.LockForJobAsync(orderId, job.Value, token)
                : await db.LockOrderAsync(orderId, isAllowed, token);
            if (order is null)
                return AftercareResult.NotFound;
            AftercareResult changed = await change(order, transaction);
            if (changed != AftercareResult.Done)
                return changed;
            await db.SaveChangesAsync(token);
            if (job is null || (job == OrderJob.Dispute && order.Dispute is { IsOpen: false }))
                await late.UpdateRiskAsync(order.BusinessId, order.BuyerId, token);
            await transaction.CommitAsync(token);
            return AftercareResult.Done;
        });
        if (job is null && result == AftercareResult.Done)
            await alerts.DeliverAsync(token);
        return result;
    }

    private async Task TellBothAsync(Order order, AlertKind kind, string text, CancellationToken token, Dictionary<Guid, Guid> owners)
    {
        Tell(order.BuyerId, order, kind, text);
        await TellSellerAsync(order, kind, text, token, owners);
    }

    private async Task TellSellerAsync(Order order, AlertKind kind, string text, CancellationToken token, Dictionary<Guid, Guid>? owners = null)
    {
        owners ??= await commerce.FindOwnersAsync([order.BusinessId], token);
        if (owners.TryGetValue(order.BusinessId, out Guid owner))
            Tell(owner, order, kind, text);
    }

    private void Tell(Guid memberId, Order order, AlertKind kind, string text) => db.OutgoingAlerts.Add(new OutgoingAlert
    {
        MemberId = memberId, Kind = kind, SubjectId = order.Id, Title = LatePayments.Fit(text), CreatedAtUtc = clock.GetUtcNow()
    });
}
