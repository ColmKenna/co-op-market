using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

/// <param name="ExpectedOn">Needed to send it: when it arrives, or from when the buyer can collect it. As yyyy-MM-dd.</param>
/// <param name="Reason">Needed to cancel it.</param>
internal sealed record ProgressInput(OrderStatus Status, string? ExpectedOn, string? Courier, string? Tracking, string? Reason)
{
    /// <param name="today">Today in Ireland.</param>
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        Dictionary<string, string[]> errors = [];
        if (Status == OrderStatus.Dispatched)
        {
            if (!DateRangeParser.TryParseWithinOneYear(ExpectedOn, today, out _))
                errors["expectedOn"] = [DateRangeParser.WithinOneYearError];
            Limit("courier", Courier, Order.CourierLimit);
            Limit("tracking", Tracking, Order.TrackingLimit);
        }

        if (Status == OrderStatus.Cancelled)
        {
            if (string.IsNullOrWhiteSpace(Reason))
                errors["reason"] = ["Tell the buyer why you cancel the order."];
            Limit("reason", Reason, Order.ReasonLimit);
        }

        return errors;

        void Limit(string key, string? value, int limit)
        {
            if (value?.Trim().Length > limit)
                errors[key] = [$"Use at most {limit} characters."];
        }
    }
}

internal enum ProgressResult
{
    /// <summary>Also the answer when it had this status already.</summary>
    Done,
    NotFound,

    /// <summary>The order can't get this status from the one it has now.</summary>
    NotNow
}

/// <summary>Lets a seller move an order they received on, step by step, or cancel it before it is sent.</summary>
internal sealed class Fulfilment(
    OrderingDbContext db, ICatalogueDirectory catalogue, ICommerceDirectory commerce, AlertSender<OrderingDbContext> alerts,
    TimeProvider clock)
{
    /// <param name="input">Validated.</param>
    public async Task<ProgressResult> MoveAsync(Guid orderId, Guid memberId, ProgressInput input, CancellationToken token)
    {
        if (await commerce.FindBusinessAsync(memberId, token) is not { } business)
            return ProgressResult.NotFound;
        ProgressResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
            // Two windows, or a button pressed twice, wait for each other here. So the stock changes once.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM [ordering].[Orders] WITH (UPDLOCK) WHERE [Id] = {orderId}", token);
            Order? order = await db.Orders.Include(sold => sold.Lines).Include(sold => sold.Invoice).AsSplitQuery()
                .SingleOrDefaultAsync(sold => sold.Id == orderId && sold.BusinessId == business.Id, token);
            if (order is null)
                return ProgressResult.NotFound;

            bool isRepeated = order.Status == input.Status;
            if (!isRepeated && !CanMove(order.Status, input.Status))
                return ProgressResult.NotNow;
            if (input.Status == OrderStatus.Dispatched)
                // Also when it is sent already, to correct a tracking number.
                (order.ExpectedOn, order.Courier, order.Tracking) = (
                    DateOnly.ParseExact(input.ExpectedOn!, "yyyy-MM-dd"), ContactRules.Clean(input.Courier),
                    ContactRules.Clean(input.Tracking));
            if (!isRepeated)
                await ApplyAsync(order, input, transaction, token);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return ProgressResult.Done;
        });
        if (result == ProgressResult.Done)
            await alerts.DeliverAsync(token);
        return result;
    }

    internal static bool CanMove(OrderStatus from, OrderStatus to) => (from, to) is
        (OrderStatus.Placed, OrderStatus.Processing or OrderStatus.Cancelled) or
        (OrderStatus.Processing, OrderStatus.Dispatched or OrderStatus.Cancelled) or
        (OrderStatus.Dispatched, OrderStatus.Delivered);

    private async Task ApplyAsync(Order order, ProgressInput input, IDbContextTransaction transaction, CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        order.Status = input.Status;
        order.Steps.Add(new OrderStep { OrderId = order.Id, Status = input.Status, AtUtc = now });
        if (input.Status == OrderStatus.Cancelled)
        {
            order.CancelReason = input.Reason!.Trim().ReplaceLineEndings("\n");
            order.Invoice.Status = InvoiceStatus.Void;
            // Nobody should be asked to pay for it any more.
            order.Invoice.EmailDueAtUtc = null;
        }

        if (input.Status is OrderStatus.Dispatched or OrderStatus.Cancelled)
            await catalogue.ReleaseAsync(
                transaction.GetDbTransaction(), order.Lines.ToDictionary(line => line.ProductId, line => line.Quantity),
                hasLeft: input.Status == OrderStatus.Dispatched, token);
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = order.BuyerId, SubjectId = order.Id, CreatedAtUtc = now, Title = Describe(order),
            Kind = input.Status switch
            {
                OrderStatus.Processing => AlertKind.OrderProcessing,
                OrderStatus.Dispatched => AlertKind.OrderDispatched,
                OrderStatus.Delivered => AlertKind.OrderDelivered,
                OrderStatus.Cancelled => AlertKind.OrderCancelled,
                _ => throw new InvalidOperationException($"No alert for {input.Status}.")
            }
        });
    }

    /// <summary>What the buyer reads. It fits in an alert, because the tracking number is cut off first.</summary>
    internal static string Describe(Order order)
    {
        string text = order.Status switch
        {
            OrderStatus.Processing => $"{order.Seller.Name} is preparing order {order.Number}",
            OrderStatus.Dispatched when order.DeliverTo is null =>
                $"You can collect order {order.Number} from {order.Seller.Name} from {InvoiceDocument.Date(order.ExpectedOn!.Value)}",
            OrderStatus.Dispatched => string.Join(
                ", ",
                new[]
                {
                    $"Order {order.Number} from {order.Seller.Name} is on its way",
                    $"expected on {InvoiceDocument.Date(order.ExpectedOn!.Value)}", order.Courier, order.Tracking
                }.Where(part => part is not null)),
            OrderStatus.Delivered when order.DeliverTo is null => $"You collected order {order.Number} from {order.Seller.Name}",
            OrderStatus.Delivered => $"Order {order.Number} from {order.Seller.Name} was delivered",
            OrderStatus.Cancelled => $"{order.Seller.Name} cancelled order {order.Number}. See why",
            _ => throw new InvalidOperationException($"No words for {order.Status}.")
        };
        return text.Length <= Alert.TitleMaxLength ? text : text[..(Alert.TitleMaxLength - 1)] + "…";
    }
}
