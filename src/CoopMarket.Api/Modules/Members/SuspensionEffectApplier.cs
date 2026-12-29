using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Applies and settles cross-module side effects of starting or ending a member suspension.</summary>
internal sealed class SuspensionEffectApplier(
    MembersDbContext db,
    MemberVisibility visibility,
    IMemberExchanges exchanges,
    IEscalations escalations,
    TimeProvider clock,
    ILogger<SuspensionEffectApplier> logger)
{
    /// <summary>
    ///     How long the effects are repeated after a change. Something that the member or somebody else sent at the same
    ///     moment is caught that way.
    /// </summary>
    private static readonly TimeSpan SettlesAfter = TimeSpan.FromMinutes(1);

    /// <summary>A failure is only logged, because the job that runs every minute tries again.</summary>
    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        List<Suspension> waiting = await db.Suspensions.AsNoTracking()
            .Where(suspension => suspension.MustApply)
            .ToListAsync(cancellationToken);
        foreach (Suspension suspension in waiting)
            try
            {
                if (suspension.EndedAtUtc is null)
                {
                    await visibility.SetHiddenAsync(suspension.MemberId, isHidden: true, cancellationToken);
                    await exchanges.SuspendAsync(suspension.MemberId, suspension.Id, cancellationToken);
                    await escalations.SettleForSuspendedAsync(suspension.MemberId, suspension.StartedBy, cancellationToken);
                }
                else if (!await db.Suspensions.AsNoTracking().Running()
                             .AnyAsync(running => running.MemberId == suspension.MemberId, cancellationToken))
                {
                    await visibility.SetHiddenAsync(suspension.MemberId, isHidden: false, cancellationToken);
                }

                if (clock.GetUtcNow() >= (suspension.EndedAtUtc ?? suspension.StartedAtUtc) + SettlesAfter)
                    await db.Suspensions.Where(done => done.Id == suspension.Id && done.EndedAtUtc == suspension.EndedAtUtc)
                        .ExecuteUpdateAsync(update => update.SetProperty(done => done.MustApply, false), cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(error, "Suspension {SuspensionId} is waiting to take full effect", suspension.Id);
            }
    }
}
