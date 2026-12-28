using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Pagination;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Moderation;

internal sealed class ModerationOptions
{
    /// <summary>How long a closed case is kept.</summary>
    public int HistoryYears { get; set; } = 6;
}

/// <summary>What a report is about, looked up by whoever receives it.</summary>
/// <param name="Type">What kind of thing.</param>
/// <param name="Id">The listing, the member's profile, the exchange or the rating.</param>
/// <param name="MemberId">The member whose listing or behaviour it is.</param>
/// <param name="Title">The listing's title, which rating it is, or empty for a member.</param>
/// <param name="Description">The listing's description, what the rating says, or null.</param>
internal sealed record ReportedSubject(ReportSubject Type, Guid Id, Guid MemberId, string Title, string? Description = null);

/// <summary>Reports, and what moderators decide about them.</summary>
internal sealed class Cases(
    ModerationDbContext db, AlertSender<ModerationDbContext> alerts, TimeProvider clock, CaseHousekeeping housekeeping)
    : IEscalations, IReportedConversations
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

            ModerationCase moderated = await FindOrCreateOpenCaseAsync(subject, cancellationToken);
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
            catch (DbUpdateException error) when (attempt < MaxAttempts && IsRetryableReportError(error))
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
        List<ModerationCase> cases = await BuildQueueQuery(closed, moderatorId, page).ToListAsync(cancellationToken);
        return ([.. cases.Take(PageSize)], cases.Count > PageSize);
    }

    internal IQueryable<ModerationCase> BuildQueueQuery(bool closed, Guid? moderatorId, int page)
    {
        IQueryable<ModerationCase> found = db.Cases.AsNoTracking().AsSplitQuery()
            .Include(moderated => moderated.Reports.OrderBy(report => report.ReportedAtUtc));
        found = closed
            ? found.Where(moderated => moderated.Outcome != null && moderated.ClosedAtUtc != null)
            : found.Where(moderated => moderated.Outcome == null);
        if (moderatorId is { } own)
            found = found.Where(moderated => moderated.MemberId != own && moderated.Reports.All(report => report.ReporterId != own));
        found = closed
            ? found.OrderByDescending(moderated => moderated.ClosedAtUtc).ThenBy(moderated => moderated.Id)
            : found.OrderByDescending(moderated => moderated.Severity).ThenBy(moderated => moderated.OpenedAtUtc).ThenBy(moderated => moderated.Id);
        return found.Skip((page - 1) * PageSize).Take(PageSize + 1);
    }

    /// <summary>One page of the escalated cases that wait for an administrator, longest waiting first.</summary>
    /// <param name="administratorId">The administrator's own profile, if any. Cases they are part of are left out.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public Task<(IReadOnlyList<ModerationCase> Cases, bool HasMore)> FindEscalatedAsync(
        Guid? administratorId, int page, CancellationToken cancellationToken)
    {
        IQueryable<ModerationCase> found = Escalated().AsNoTracking().AsSplitQuery()
            .Include(moderated => moderated.Reports.OrderBy(report => report.ReportedAtUtc));
        if (administratorId is { } own)
            found = found.Where(moderated => moderated.MemberId != own && moderated.Reports.All(report => report.ReporterId != own));
        return found.OrderBy(moderated => moderated.ClosedAtUtc).ThenBy(moderated => moderated.Id)
            .ToOffsetPageAsync(page, PageSize, cancellationToken);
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
                QueueCloseAlerts(moderated, outcome, reporters);
            },
            cancellationToken);
        if (!closed || !isSeen)
            return false;

        await housekeeping.RemoveReportedAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    internal static bool IsRetryableReportError(DbUpdateException error) =>
        error is DbUpdateConcurrencyException ||
        error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey };

    private async Task<ModerationCase> FindOrCreateOpenCaseAsync(ReportedSubject subject, CancellationToken cancellationToken)
    {
        ModerationCase? moderated = await db.Cases.SingleOrDefaultAsync(
            open => open.Outcome == null && open.SubjectType == subject.Type && open.SubjectId == subject.Id &&
                    open.MemberId == subject.MemberId,
            cancellationToken);
        if (moderated is not null)
            return moderated;

        moderated = new ModerationCase
        {
            SubjectType = subject.Type,
            SubjectId = subject.Id,
            MemberId = subject.MemberId,
            Title = subject.Title,
            Description = subject.Description,
            OpenedAtUtc = clock.GetUtcNow()
        };
        db.Cases.Add(moderated);
        return moderated;
    }

    private void QueueCloseAlerts(ModerationCase moderated, CaseOutcome outcome, IReadOnlyList<Guid> reporters)
    {
        foreach (Guid reporter in reporters)
            Alert(moderated, reporter, outcome == CaseOutcome.Dismissed ? AlertKind.ReportDismissed : AlertKind.ReportUpheld,
                // Ratings don't say who wrote them.
                moderated.SubjectType == ReportSubject.Rating ? null : moderated.MemberId);
        if (moderated.IsKnownToMember)
            Alert(
                moderated, moderated.MemberId,
                outcome switch
                {
                    CaseOutcome.ListingRemoved => AlertKind.OwnListingTakenDown,
                    CaseOutcome.RatingRemoved => AlertKind.OwnRatingTakenDown,
                    _ => AlertKind.WarningReceived
                }, actorId: null);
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
