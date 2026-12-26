using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

internal sealed class SuspensionOptions
{
    /// <summary>Where a suspended member can object, and where anyone can ask what the copy of their data leaves out.</summary>
    public string ContactEmail { get; set; } = "";

    /// <summary>How long a suspension is kept after it ended.</summary>
    public int HistoryYears { get; set; } = 6;
}

internal sealed record RunningSuspension(Guid MemberId, string MemberName, DateTimeOffset StartedAtUtc);

/// <summary>Who may not take part, and why.</summary>
internal sealed class Suspensions(
    MembersDbContext db, IListingDirectory listings, IMemberExchanges exchanges, ICommerceDirectory commerce,
    IEscalations escalations, AlertSender<MembersDbContext> alerts, IOptions<SuspensionOptions> options,
    TimeProvider clock, ILogger<Suspensions> logger)
{
    public const int PageSize = 20;

    private const int DuplicatePrimaryKey = 2627;
    private const int DuplicateIndexKey = 2601;

    /// <summary>
    ///     How long the effects are repeated after a change. Something that the member or somebody else sent at the same
    ///     moment is caught that way.
    /// </summary>
    private static readonly TimeSpan SettlesAfter = TimeSpan.FromMinutes(1);

    /// <returns>The suspension that keeps the member from taking part now, or null.</returns>
    public Task<Suspension?> FindRunningAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Suspensions.AsNoTracking().SingleOrDefaultAsync(
            suspension => suspension.MemberId == memberId && suspension.EndedAtUtc == null, cancellationToken);

    /// <summary>One page of the members who are suspended now, latest first.</summary>
    public async Task<(IReadOnlyList<RunningSuspension> Running, bool HasMore)> FindRunningAsync(
        int page, CancellationToken cancellationToken)
    {
        List<RunningSuspension> found = await (
                from suspension in db.Suspensions
                join member in db.Members on suspension.MemberId equals member.Id
                where suspension.EndedAtUtc == null
                orderby suspension.StartedAtUtc descending, suspension.Id
                select new RunningSuspension(member.Id, member.DisplayName, suspension.StartedAtUtc))
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    /// <summary>Everything on record about a member, latest first.</summary>
    public Task<List<Suspension>> FindHistoryAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Suspensions.AsNoTracking().Where(suspension => suspension.MemberId == memberId)
            .OrderByDescending(suspension => suspension.StartedAtUtc).ToListAsync(cancellationToken);

    /// <summary>Suspends a member at once, and then sees to their listings and arrangements. Safe to repeat.</summary>
    /// <returns>Whether this suspension is on record. It isn't when another one runs.</returns>
    public async Task<bool> StartAsync(Suspension suspension, CancellationToken cancellationToken)
    {
        db.Suspensions.Add(suspension);
        Alert(suspension.MemberId, AlertKind.AccountSuspended);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey })
        {
            db.ChangeTracker.Clear();
            return await db.Suspensions.AnyAsync(
                sent => sent.Id == suspension.Id && sent.MemberId == suspension.MemberId, cancellationToken);
        }

        await ApplyAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <summary>Reinstates a member. What the suspension closed stays closed.</summary>
    /// <returns>Whether it ended now. It doesn't when it had ended before.</returns>
    public async Task<bool> EndAsync(Guid id, string accountId, CancellationToken cancellationToken)
    {
        if (await db.Suspensions.SingleOrDefaultAsync(running => running.Id == id && running.EndedAtUtc == null, cancellationToken)
            is not { } suspension)
            return false;

        suspension.End(accountId, clock.GetUtcNow());
        Alert(suspension.MemberId, AlertKind.AccountReinstated);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another administrator ended it at the same moment.
            db.ChangeTracker.Clear();
            return false;
        }

        await ApplyAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <summary>Finishes what is waiting, forgets old suspensions, and delivers any alerts that are still waiting.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        await ApplyAsync(cancellationToken);
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-options.Value.HistoryYears);
        await db.Suspensions.Where(suspension => suspension.EndedAtUtc < cutoff && !suspension.MustApply)
            .ExecuteDeleteAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
    }

    /// <summary>A failure is only logged, because the job that runs every minute tries again.</summary>
    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        List<Suspension> waiting = await db.Suspensions.AsNoTracking().Where(suspension => suspension.MustApply)
            .ToListAsync(cancellationToken);
        foreach (Suspension suspension in waiting)
            try
            {
                if (suspension.EndedAtUtc is null)
                {
                    await listings.SetHiddenAsync(suspension.MemberId, isHidden: true, cancellationToken);
                    await commerce.SetHiddenAsync(suspension.MemberId, isHidden: true, cancellationToken);
                    await exchanges.SuspendAsync(suspension.MemberId, suspension.Id, cancellationToken);
                    await escalations.SettleForSuspendedAsync(suspension.MemberId, suspension.StartedBy, cancellationToken);
                }
                else if (await FindRunningAsync(suspension.MemberId, cancellationToken) is null)
                {
                    await listings.SetHiddenAsync(suspension.MemberId, isHidden: false, cancellationToken);
                    await commerce.SetHiddenAsync(suspension.MemberId, isHidden: false, cancellationToken);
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

    private void Alert(Guid memberId, AlertKind kind) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId,
            Kind = kind,
            SubjectId = memberId,
            Title = "",
            CreatedAtUtc = clock.GetUtcNow()
        });
}
