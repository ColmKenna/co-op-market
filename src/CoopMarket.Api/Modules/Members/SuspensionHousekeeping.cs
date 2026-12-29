using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Scheduled suspension maintenance: applying pending effects, forgetting expired history, and delivering alerts.</summary>
internal sealed class SuspensionHousekeeping(
    MembersDbContext db,
    SuspensionEffectApplier effects,
    AlertSender<MembersDbContext> alerts,
    IOptions<SuspensionOptions> options,
    TimeProvider clock)
{
    /// <summary>Finishes what is waiting, forgets old suspensions, and delivers any alerts that are still waiting.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        await effects.ApplyAsync(cancellationToken);
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-options.Value.HistoryYears);
        await db.Suspensions.Where(suspension => suspension.EndedAtUtc < cutoff && !suspension.MustApply)
            .ExecuteDeleteAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
    }
}
