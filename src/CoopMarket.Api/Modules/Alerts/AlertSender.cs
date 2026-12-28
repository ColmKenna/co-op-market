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
    public Task DeliverAsync(CancellationToken cancellationToken) => DeliverAsync(false, cancellationToken);

    /// <summary>Finish the committed batch without chasing new alerts being queued by other requests.</summary>
    internal Task DrainAsync(CancellationToken token) => DeliverAsync(true, token);

    private async Task DeliverAsync(bool drain, CancellationToken token)
    {
        try
        {
            var pending = db.Set<OutgoingAlert>().AsNoTracking();
            if (drain)
            {
                long through = await pending.MaxAsync(alert => (long?)alert.Id, token) ?? 0;
                pending = pending.Where(alert => alert.Id <= through);
            }
            while (true)
            {
                var waiting = await pending.OrderBy(alert => alert.Id).Take(BatchSize).ToListAsync(token);
                if (waiting.Count == 0)
                    return;

                await inbox.ReceiveAsync(waiting, token);
                long[] deliveredIds = [.. waiting.Select(alert => alert.Id)];
                await db.Set<OutgoingAlert>().Where(sent => deliveredIds.Contains(sent.Id)).ExecuteDeleteAsync(token);
                if (!drain || waiting.Count < BatchSize)
                    return;
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogError(error, "Alerts from {Module} are waiting to be delivered", typeof(TContext).Name);
        }
    }
}
