using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Describes how a batch of entities is mutated, identified, and retried per item on write conflict.</summary>
internal sealed record BatchMutation<T>(
    Func<T, bool> Apply,
    Func<T, Guid> GetId,
    Func<DbUpdateException, bool> ShouldFallback,
    Func<Guid, CancellationToken, Task<bool>> FallbackAsync);

/// <summary>Saves a batch of changes in one round trip, falling back per item on write conflicts.</summary>
internal static class ExchangesBatchSaver
{
    public static async Task<int> SaveAsync<T>(
        ExchangesDbContext db, AlertSender<ExchangesDbContext> alerts,
        IReadOnlyList<T> batch, BatchMutation<T> mutation, CancellationToken cancellationToken)
    {
        int changed = 0;
        foreach (T item in batch)
        {
            if (mutation.Apply(item))
                changed++;
        }

        if (changed == 0)
        {
            db.ChangeTracker.Clear();
            return 0;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            await alerts.DeliverAsync(cancellationToken);
            return changed;
        }
        catch (DbUpdateException error) when (mutation.ShouldFallback(error))
        {
            db.ChangeTracker.Clear();
            int saved = 0;
            foreach (Guid id in batch.Select(mutation.GetId))
            {
                if (await mutation.FallbackAsync(id, cancellationToken))
                    saved++;
            }

            if (saved > 0)
                await alerts.DeliverAsync(cancellationToken);
            return saved;
        }
    }
}
