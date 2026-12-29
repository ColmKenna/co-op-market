using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed class WithdrawalSettlement(
    OrderingDbContext db, ICatalogueDirectory catalogue, Payments payments, TimeProvider clock)
{
    /// <returns>Whether all lines have now been withdrawn.</returns>
    public async Task<bool> ApplyAsync(
        Order order, Guid withdrawalId, OrderLine[] lines, IDbContextTransaction transaction, CancellationToken token)
    {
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
        return isAll;
    }
}
