using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Pagination;
using Microsoft.EntityFrameworkCore;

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
    MembersDbContext db,
    SuspensionEffectApplier effects,
    AlertSender<MembersDbContext> alerts,
    TimeProvider clock)
{
    public const int PageSize = 20;

    /// <returns>The suspension that keeps the member from taking part now, or null.</returns>
    public Task<Suspension?> FindRunningAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Suspensions.AsNoTracking()
            .Running()
            .SingleOrDefaultAsync(suspension => suspension.MemberId == memberId, cancellationToken);

    /// <summary>One page of the members who are suspended now, latest first.</summary>
    public Task<(IReadOnlyList<RunningSuspension> Running, bool HasMore)> FindRunningAsync(
        int page, CancellationToken cancellationToken) =>
        (from suspension in db.Suspensions.Running()
         join member in db.Members on suspension.MemberId equals member.Id
         orderby suspension.StartedAtUtc descending, suspension.Id
         select new RunningSuspension(member.Id, member.DisplayName, suspension.StartedAtUtc))
            .ToOffsetPageAsync(page, PageSize, cancellationToken);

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
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateKey(error))
        {
            db.ChangeTracker.Clear();
            return await db.Suspensions.AnyAsync(
                sent => sent.Id == suspension.Id && sent.MemberId == suspension.MemberId, cancellationToken);
        }

        await db.Vouches
            .Where(vouch => vouch.SubjectId == suspension.MemberId && vouch.IsChampion && vouch.WithdrawnAtUtc == null)
            .ExecuteUpdateAsync(
                update => update.SetProperty(vouch => vouch.WithdrawnAtUtc, suspension.StartedAtUtc),
                cancellationToken);
        await effects.ApplyAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <summary>Reinstates a member. What the suspension closed stays closed.</summary>
    /// <returns>Whether it ended now. It doesn't when it had ended before.</returns>
    public async Task<bool> EndAsync(Guid id, string accountId, CancellationToken cancellationToken)
    {
        if (await db.Suspensions.Running().SingleOrDefaultAsync(running => running.Id == id, cancellationToken)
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

        await effects.ApplyAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return true;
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
