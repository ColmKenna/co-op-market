using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Saves each change to an exchange together with its alerts.</summary>
internal sealed class ExchangeWriter(ExchangesDbContext db, AlertSender<ExchangesDbContext> alerts, TimeProvider clock)
{
    /// <summary>Changes an exchange, which may have ended.</summary>
    /// <param name="id">The exchange.</param>
    /// <param name="change">Makes the change, or returns false when it doesn't apply.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it was saved.</returns>
    public async Task<bool> ChangeAsync(Guid id, Func<Exchange, bool> change, CancellationToken cancellationToken)
    {
        if (!await ChangeWithoutDeliveryAsync(id, change, cancellationToken))
            return false;

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <summary>Changes a batch of open exchanges in one save, falling back per item on concurrency conflicts.</summary>
    /// <returns>How many exchanges were saved.</returns>
    public async Task<int> ChangeBatchAsync(
        IReadOnlyList<Exchange> batch, Func<Exchange, bool> change, CancellationToken cancellationToken)
    {
        int changed = 0;
        foreach (Exchange exchange in batch)
        {
            if (ChangeIfOpen(exchange))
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
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            int saved = 0;
            foreach (Guid id in batch.Select(exchange => exchange.Id))
            {
                if (await ChangeWithoutDeliveryAsync(id, ChangeIfOpen, cancellationToken))
                    saved++;
            }

            if (saved > 0)
                await alerts.DeliverAsync(cancellationToken);
            return saved;
        }

        // Someone may have ended one since the batch was loaded.
        bool ChangeIfOpen(Exchange exchange) => exchange.IsOpen && change(exchange);
    }

    private async Task<bool> ChangeWithoutDeliveryAsync(Guid id, Func<Exchange, bool> change, CancellationToken cancellationToken)
    {
        Exchange? exchange = await db.Exchanges.Include(exchange => exchange.Request)
            .SingleOrDefaultAsync(exchange => exchange.Id == id, cancellationToken);
        if (exchange is null || !change(exchange))
            return false;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone else changed it first, so nothing was saved, not even the alert.
            db.ChangeTracker.Clear();
            return false;
        }

        return true;
    }

    /// <summary>Tells the other member what this one did.</summary>
    public void AlertOther(Exchange exchange, Guid actorId, AlertKind kind) =>
        Alert(exchange, exchange.Request.OtherMember(actorId), kind, actorId);

    /// <summary>Tells a member something. Call it while changing the exchange.</summary>
    /// <param name="exchange">What it is about.</param>
    /// <param name="memberId">Who to tell.</param>
    /// <param name="kind">What happened, or null to only settle what was urgent.</param>
    /// <param name="actorId">Who did it, or null when nobody did.</param>
    public void Alert(Exchange exchange, Guid memberId, AlertKind? kind, Guid? actorId = null) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId,
            Kind = kind,
            SubjectId = exchange.Id,
            Title = exchange.Request.ListingTitle,
            ActorId = actorId,
            CreatedAtUtc = clock.GetUtcNow()
        });
}
