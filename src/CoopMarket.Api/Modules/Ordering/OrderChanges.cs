using System.Linq.Expressions;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Retries the whole locked change. Only committed changes may send alerts.</summary>
internal sealed class OrderChanges(OrderingDbContext db, LatePayments late, AlertSender<OrderingDbContext> alerts)
{
    internal async Task<T> RunAsync<T>(
        Guid id, Expression<Func<Order, bool>> allowed, OrderChange operation,
        Func<Order, IDbContextTransaction, Task<T>> change, T notFound, T done, CancellationToken token, OrderJob? job = null)
        where T : struct, Enum
    {
        T result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var order = job.HasValue
                ? await db.LockForJobAsync(id, job.Value, token)
                : await db.LockOrderAsync(id, allowed, operation, token);
            if (order is null)
                return notFound;

            T outcome = await change(order, transaction);
            if (!EqualityComparer<T>.Default.Equals(outcome, done))
                return outcome;

            await db.SaveChangesAsync(token);
            if (job is null || (job == OrderJob.Dispute && order.Dispute is { IsOpen: false }))
                await late.UpdateRiskAsync(order.BusinessId, order.BuyerId, token);
            await transaction.CommitAsync(token);
            return done;
        });
        if (job is null && EqualityComparer<T>.Default.Equals(result, done))
            await alerts.DeliverAsync(token);
        return result;
    }
}
