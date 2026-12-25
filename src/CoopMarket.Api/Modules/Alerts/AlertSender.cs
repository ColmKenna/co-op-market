using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Delivers the alerts that a module saved with its own changes.</summary>
internal sealed class AlertSender<TContext>(TContext db, AlertInbox inbox, ILogger<AlertSender<TContext>> logger)
    where TContext : DbContext
{
    private const int BatchSize = 200;

    /// <summary>
    ///     Delivers what is waiting, oldest first. Call it after saving. A failure is only logged, because the change is
    ///     already saved and <see cref="EveryMinute" /> tries again.
    /// </summary>
    public async Task DeliverAsync(CancellationToken cancellationToken)
    {
        try
        {
            List<OutgoingAlert> waiting = await db.Set<OutgoingAlert>().AsNoTracking()
                .OrderBy(alert => alert.Id).Take(BatchSize).ToListAsync(cancellationToken);
            if (waiting.Count == 0)
                return;

            await inbox.ReceiveAsync(waiting, cancellationToken);
            long[] deliveredIds = [.. waiting.Select(alert => alert.Id)];
            await db.Set<OutgoingAlert>().Where(sent => deliveredIds.Contains(sent.Id)).ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Alerts from {Module} are waiting to be delivered", typeof(TContext).Name);
        }
    }
}
