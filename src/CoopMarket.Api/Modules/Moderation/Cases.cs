using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Moderation;

internal sealed class ModerationOptions
{
    /// <summary>How long a closed case is kept.</summary>
    public int HistoryYears { get; set; } = 6;
}

/// <summary>What a report is about, looked up by whoever receives it.</summary>
/// <param name="Type">What kind of thing.</param>
/// <param name="Id">The listing, the member's profile or the exchange.</param>
/// <param name="MemberId">The member whose listing or behaviour it is.</param>
/// <param name="Title">The listing's title, or empty for a member.</param>
/// <param name="Description">The listing's description, or null.</param>
internal sealed record ReportedSubject(ReportSubject Type, Guid Id, Guid MemberId, string Title, string? Description = null);

/// <summary>Reports, and what moderators decide about them.</summary>
internal sealed class Cases(
    ModerationDbContext db, IListingDirectory listings, IOpenRequests requests, AlertSender<ModerationDbContext> alerts,
    IOptions<ModerationOptions> options, TimeProvider clock, ILogger<Cases> logger) : IEscalations, IReportedConversations
{
    public const int PageSize = 20;

    private const int DuplicatePrimaryKey = 2627;
    private const int DuplicateIndexKey = 2601;
    private const int MaxAttempts = 10;

    /// <summary>Adds a report to the open case about the same thing, or opens one. Safe to repeat.</summary>
    /// <returns>The case, or null when the report's ID belongs to another report.</returns>
    public async Task<Guid?> ReportAsync(
        Guid id, Guid reporterId, ReportedSubject subject, ReportReason reason, string details, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (await db.Reports.AsNoTracking().SingleOrDefaultAsync(report => report.Id == id, cancellationToken) is { } sent)
                return sent.ReporterId == reporterId ? sent.CaseId : null;

            ModerationCase? moderated = await db.Cases.SingleOrDefaultAsync(
                open => open.Outcome == null && open.SubjectType == subject.Type && open.SubjectId == subject.Id &&
                        open.MemberId == subject.MemberId,
                cancellationToken);
            if (moderated is null)
                db.Cases.Add(moderated = new ModerationCase
                {
                    SubjectType = subject.Type,
                    SubjectId = subject.Id,
                    MemberId = subject.MemberId,
                    Title = subject.Title,
                    Description = subject.Description,
                    OpenedAtUtc = clock.GetUtcNow()
                });
            var report = new Report
            {
                Id = id,
                CaseId = moderated.Id,
                ReporterId = reporterId,
                Reason = reason,
                Details = details,
                ReportedAtUtc = clock.GetUtcNow()
            };
            moderated.Add(report);
            db.Reports.Add(report);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return moderated.Id;
            }
            catch (DbUpdateException error) when (
                attempt < MaxAttempts &&
                (error is DbUpdateConcurrencyException ||
                 error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey }))
            {
                // The case was opened, changed or closed at the same moment, or the same form was sent twice.
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <returns>The case with its reports and history, or null.</returns>
    public Task<ModerationCase?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cases.AsNoTracking().AsSplitQuery()
            .Include(moderated => moderated.Reports.OrderBy(report => report.ReportedAtUtc))
            .Include(moderated => moderated.Events.OrderBy(step => step.Id))
            .SingleOrDefaultAsync(moderated => moderated.Id == id, cancellationToken);

    /// <summary>One page of the open cases, most severe and then oldest first, or of the closed ones, newest first.</summary>
    /// <param name="closed">Which ones.</param>
    /// <param name="moderatorId">The moderator's own profile, if any. Cases they are part of are left out.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public async Task<(IReadOnlyList<ModerationCase> Cases, bool HasMore)> FindAsync(
        bool closed, Guid? moderatorId, int page, CancellationToken cancellationToken)
    {
        IQueryable<ModerationCase> found = db.Cases.AsNoTracking().AsSplitQuery()
            .Include(moderated => moderated.Reports.OrderBy(report => report.ReportedAtUtc))
            .Where(moderated => (moderated.Outcome != null) == closed);
        if (moderatorId is { } own)
            found = found.Where(moderated => moderated.MemberId != own && moderated.Reports.All(report => report.ReporterId != own));
        found = closed
            ? found.OrderByDescending(moderated => moderated.ClosedAtUtc).ThenBy(moderated => moderated.Id)
            : found.OrderByDescending(moderated => moderated.Severity).ThenBy(moderated => moderated.OpenedAtUtc).ThenBy(moderated => moderated.Id);
        List<ModerationCase> cases = await found.Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. cases.Take(PageSize)], cases.Count > PageSize);
    }

    /// <summary>One page of the escalated cases that wait for an administrator, longest waiting first.</summary>
    /// <param name="administratorId">The administrator's own profile, if any. Cases they are part of are left out.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public async Task<(IReadOnlyList<ModerationCase> Cases, bool HasMore)> FindEscalatedAsync(
        Guid? administratorId, int page, CancellationToken cancellationToken)
    {
        IQueryable<ModerationCase> found = Escalated().AsNoTracking().AsSplitQuery()
            .Include(moderated => moderated.Reports.OrderBy(report => report.ReportedAtUtc));
        if (administratorId is { } own)
            found = found.Where(moderated => moderated.MemberId != own && moderated.Reports.All(report => report.ReporterId != own));
        List<ModerationCase> cases = await found.OrderBy(moderated => moderated.ClosedAtUtc).ThenBy(moderated => moderated.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. cases.Take(PageSize)], cases.Count > PageSize);
    }

    /// <summary>Records that an administrator won't suspend the member of an escalated case.</summary>
    /// <returns>Whether the decision counts. It doesn't when the case no longer waited for one.</returns>
    public async Task<bool> DeclineAsync(Guid id, string note, string accountId, CancellationToken cancellationToken) =>
        await Escalated().SingleOrDefaultAsync(moderated => moderated.Id == id, cancellationToken) is { } moderated &&
        await SettleAsync(moderated, ReviewOutcome.NotSuspended, note, accountId, cancellationToken);

    public Task<bool> IsWaitingAsync(Guid caseId, Guid memberId, Guid? administratorId, CancellationToken cancellationToken) =>
        Escalated().AnyAsync(
            moderated => moderated.Id == caseId && moderated.MemberId == memberId &&
                         moderated.Reports.All(report => report.ReporterId != administratorId),
            cancellationToken);

    public async Task SettleForSuspendedAsync(Guid memberId, string accountId, CancellationToken cancellationToken)
    {
        foreach (ModerationCase moderated in await Escalated().Where(moderated => moderated.MemberId == memberId).ToListAsync(cancellationToken))
            await SettleAsync(moderated, ReviewOutcome.Suspended, note: null, accountId, cancellationToken);
    }

    public Task<List<Guid>> FindOpenAsync(IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
        db.Cases.Where(moderated => moderated.Outcome == null && moderated.SubjectType == ReportSubject.Conversation &&
                                    conversationIds.Contains(moderated.SubjectId))
            .Select(moderated => moderated.SubjectId).ToListAsync(cancellationToken);

    private IQueryable<ModerationCase> Escalated() =>
        db.Cases.Where(moderated => moderated.Outcome == CaseOutcome.Escalated && moderated.Review == null);

    private async Task<bool> SettleAsync(
        ModerationCase moderated, ReviewOutcome review, string? note, string accountId, CancellationToken cancellationToken)
    {
        moderated.Settle(review, note, accountId, clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another administrator decided at the same moment.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>How often a moderator has already acted on reports about a member.</summary>
    public Task<int> CountEarlierAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Cases.CountAsync(
            moderated => moderated.MemberId == memberId && moderated.Outcome != null && moderated.Outcome != CaseOutcome.Dismissed,
            cancellationToken);

    /// <returns>Whether the severity was saved. It isn't once the case is closed.</returns>
    public Task<bool> RankAsync(Guid id, Severity severity, string accountId, CancellationToken cancellationToken) =>
        ChangeAsync(id, moderated => moderated.Rank(severity, accountId, clock.GetUtcNow()), cancellationToken);

    /// <summary>Records for good that a moderator opens a private conversation. Call it before showing any of it.</summary>
    /// <returns>Whether they may. They can't once the case is closed.</returns>
    public Task<bool> OpenConversationAsync(Guid id, string accountId, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            moderated =>
            {
                DateTimeOffset now = clock.GetUtcNow();
                moderated.Events.Add(new CaseEvent { AccountId = accountId, AtUtc = now, Kind = CaseEventKind.ConversationRead });
                db.ConversationAccesses.Add(new ConversationAccess
                {
                    ConversationId = moderated.SubjectId,
                    CaseId = id,
                    AccountId = accountId,
                    AtUtc = now
                });
            },
            cancellationToken);

    /// <summary>Closes a case, and tells the members it concerns.</summary>
    /// <returns>Whether the decision counts. It doesn't when the case was closed or got another report meanwhile.</returns>
    public async Task<bool> CloseAsync(
        Guid id, CaseOutcome outcome, string? note, int reportCount, string accountId, CancellationToken cancellationToken)
    {
        List<Guid> reporters = await db.Reports.Where(report => report.CaseId == id)
            .Select(report => report.ReporterId).Distinct().ToListAsync(cancellationToken);
        bool isSeen = true;
        bool closed = await ChangeAsync(
            id,
            moderated =>
            {
                // Someone may have reported it again since the moderator looked.
                if (moderated.ReportCount != reportCount)
                {
                    isSeen = false;
                    return;
                }

                moderated.Close(outcome, note, accountId, clock.GetUtcNow());
                foreach (Guid reporter in reporters)
                    Alert(moderated, reporter, outcome == CaseOutcome.Dismissed ? AlertKind.ReportDismissed : AlertKind.ReportUpheld, moderated.MemberId);
                if (moderated.IsKnownToMember)
                    Alert(
                        moderated, moderated.MemberId,
                        outcome == CaseOutcome.ListingRemoved ? AlertKind.OwnListingTakenDown : AlertKind.WarningReceived, actorId: null);
            },
            cancellationToken);
        if (!closed || !isSeen)
            return false;

        await RemoveListingsAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <summary>
    ///     Removes the listings that moderators decided on, forgets old cases, and delivers any alerts that are still
    ///     waiting.
    /// </summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        await RemoveListingsAsync(cancellationToken);
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-options.Value.HistoryYears);
        await db.Cases.Where(moderated => moderated.ClosedAtUtc < cutoff && !moderated.MustRemoveListing)
            .ExecuteDeleteAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
    }

    /// <summary>A failure is only logged, because the job that runs every minute tries again.</summary>
    private async Task RemoveListingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var waiting = await db.Cases.Where(moderated => moderated.MustRemoveListing)
                .Select(moderated => new { moderated.Id, ListingId = moderated.SubjectId }).ToListAsync(cancellationToken);
            foreach (var moderated in waiting)
            {
                await listings.TakeDownAsync(moderated.ListingId, cancellationToken);
                // Nobody can ask for it any more, so this misses nothing.
                await requests.CloseForRemovedListingAsync(moderated.ListingId, cancellationToken);
                await db.Cases.Where(done => done.Id == moderated.Id).ExecuteUpdateAsync(
                    update => update.SetProperty(done => done.MustRemoveListing, false), cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Listings are waiting to be removed");
        }
    }

    /// <summary>Changes a case that is still open.</summary>
    /// <returns>Whether it was saved.</returns>
    private async Task<bool> ChangeAsync(Guid id, Action<ModerationCase> change, CancellationToken cancellationToken)
    {
        if (await db.Cases.SingleOrDefaultAsync(moderated => moderated.Id == id && moderated.Outcome == null, cancellationToken)
            is not { } moderated)
            return false;

        change(moderated);
        // Even when only the history grows, so that nothing is added to a case as it closes.
        db.Entry(moderated).Property(x => x.IsRanked).IsModified = true;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private void Alert(ModerationCase moderated, Guid memberId, AlertKind kind, Guid? actorId) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId,
            Kind = kind,
            SubjectId = moderated.Id,
            Title = moderated.Title,
            ActorId = actorId,
            CreatedAtUtc = clock.GetUtcNow()
        });
}
