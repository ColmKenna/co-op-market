using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Every member's alerts.</summary>
internal sealed class AlertInbox(AlertsDbContext db, IMemberDirectory members, IApiEmailSender emailSender)
{
    public const int PageSize = 20;

    private const int MaxBatchSize = 200;
    private const int UrgentBranch = 1;
    private const int UnseenMessageBranch = 2;
    private const int CandidateIdBranch = 3;

    /// <summary>Stores an alert. Unless something else still has to happen, it settles earlier urgent ones about the same thing. Safe to repeat.</summary>
    public Task ReceiveAsync(OutgoingAlert message, CancellationToken cancellationToken) =>
        ReceiveOneAsync(message, cancellationToken);

    /// <summary>
    ///     Stores a batch of alerts in order, settling earlier urgent ones, suppressing duplicate unseen message alerts,
    ///     and ignoring duplicate alert IDs. Safe to repeat.
    /// </summary>
    public async Task ReceiveAsync(IReadOnlyList<OutgoingAlert> messages, CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
            return;

        if (messages.Count == 1)
        {
            await ReceiveOneAsync(messages[0], cancellationToken);
            return;
        }

        if (messages.Count <= MaxBatchSize)
        {
            await ReceiveChunkAsync(messages, cancellationToken);
            return;
        }

        foreach (OutgoingAlert[] chunk in messages.Chunk(MaxBatchSize))
        {
            if (chunk.Length == 1)
                await ReceiveOneAsync(chunk[0], cancellationToken);
            else
                await ReceiveChunkAsync(chunk, cancellationToken);
        }
    }

    private async Task ReceiveChunkAsync(IReadOnlyList<OutgoingAlert> messages, CancellationToken cancellationToken)
    {
        Guid[] recipientIds = [.. messages.Where(message => message.Kind is not null).Select(message => message.MemberId).Distinct()];
        Dictionary<Guid, string> presentMembers = recipientIds.Length > 0
            ? await members.FindNamesAsync(recipientIds, cancellationToken)
            : [];

        var maxSettlingTime = new Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset>();
        var messageMemberIds = new HashSet<Guid>();
        var messageSubjectIds = new HashSet<Guid>();
        var candidateAlertIds = new HashSet<Guid>();

        foreach (OutgoingAlert message in messages)
        {
            if (SettlesUrgent(message.Kind))
            {
                var key = (message.MemberId, message.SubjectId);
                if (!maxSettlingTime.TryGetValue(key, out DateTimeOffset latest) || message.CreatedAtUtc > latest)
                    maxSettlingTime[key] = message.CreatedAtUtc;
            }

            if (message.Kind is not { } kind || !presentMembers.ContainsKey(message.MemberId))
                continue;

            candidateAlertIds.Add(message.AlertId);
            if (kind == AlertKind.MessageReceived)
            {
                messageMemberIds.Add(message.MemberId);
                messageSubjectIds.Add(message.SubjectId);
            }
        }

        Guid[] settlingMembers = [.. maxSettlingTime.Keys.Select(key => key.MemberId).Distinct()];
        Guid[] settlingSubjects = [.. maxSettlingTime.Keys.Select(key => key.SubjectId).Distinct()];
        Guid[] messageMembers = [.. messageMemberIds];
        Guid[] messageSubjects = [.. messageSubjectIds];
        Guid[] alertIds = [.. candidateAlertIds];

        bool hasSettling = settlingMembers.Length > 0;
        bool hasMessages = messageMembers.Length > 0;
        bool hasCandidates = alertIds.Length > 0;
        if (!hasSettling && !hasMessages && !hasCandidates)
            return;

        try
        {
            List<ExistingAlertRow> existing = await BuildExistingAlertsQuery(
                    settlingMembers, settlingSubjects, messageMembers, messageSubjects, alertIds)
                .ToListAsync(cancellationToken);

            var existingAlertIds = new HashSet<Guid>();
            var unseenMessages = new HashSet<(Guid MemberId, Guid SubjectId)>();
            var urgentIdsToSettle = new HashSet<Guid>();
            foreach (ExistingAlertRow row in existing)
            {
                existingAlertIds.Add(row.Id);
                if (row.BranchTag == UrgentBranch &&
                    maxSettlingTime.TryGetValue((row.MemberId, row.SubjectId), out DateTimeOffset settledAt) &&
                    row.CreatedAtUtc < settledAt &&
                    urgentIdsToSettle.Add(row.Id))
                {
                    Alert stub = CreateUrgentSettlementStub(row);
                    db.Alerts.Attach(stub);
                    db.Entry(stub).Property(alert => alert.IsUrgent).IsModified = true;
                }
                else if (row.BranchTag == UnseenMessageBranch)
                    unseenMessages.Add((row.MemberId, row.SubjectId));
            }

            var toInsert = new List<Alert>(messages.Count);
            var emailsToInsert = emailSender.IsConfigured ? new List<QueuedAlertEmail>(messages.Count) : null;
            var urgentInBatch = new Dictionary<(Guid MemberId, Guid SubjectId), List<Alert>>();

            foreach (OutgoingAlert message in messages)
            {
                var key = (message.MemberId, message.SubjectId);
                if (SettlesUrgent(message.Kind) && urgentInBatch.TryGetValue(key, out List<Alert>? earlierUrgent))
                {
                    foreach (Alert urgent in earlierUrgent)
                    {
                        if (urgent.IsUrgent && urgent.CreatedAtUtc < message.CreatedAtUtc)
                            urgent.IsUrgent = false;
                    }
                }

                if (message.Kind is not { } kind || !presentMembers.ContainsKey(message.MemberId))
                    continue;

                if (!existingAlertIds.Add(message.AlertId))
                    continue;

                if (kind == AlertKind.MessageReceived && !unseenMessages.Add(key))
                    continue;

                Alert alert = CreateAlert(message, kind);
                toInsert.Add(alert);
                emailsToInsert?.Add(CreateQueuedEmail(alert));
                if (alert.IsUrgent)
                {
                    if (!urgentInBatch.TryGetValue(key, out List<Alert>? list))
                        urgentInBatch[key] = list = [];
                    list.Add(alert);
                }
            }

            if (toInsert.Count > 0)
                db.Alerts.AddRange(toInsert);
            if (emailsToInsert is { Count: > 0 })
                db.EmailQueue.AddRange(emailsToInsert);

            if (!db.ChangeTracker.HasChanges())
                return;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
            {
                // A concurrent worker delivered one of these alerts; fall back per item so the rest still succeed.
                db.ChangeTracker.Clear();
                foreach (OutgoingAlert message in messages)
                    await ReceiveOneAsync(message, cancellationToken);
            }
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private IQueryable<ExistingAlertRow> BuildExistingAlertsQuery(
        Guid[] settlingMembers,
        Guid[] settlingSubjects,
        Guid[] messageMembers,
        Guid[] messageSubjects,
        Guid[] alertIds)
    {
        IQueryable<ExistingAlertRow>? query = null;

        if (settlingMembers.Length > 0)
        {
            IQueryable<ExistingAlertRow> urgent = db.Alerts
                .AsNoTracking()
                .Where(alert => alert.IsUrgent &&
                                settlingMembers.Contains(alert.MemberId) &&
                                settlingSubjects.Contains(alert.SubjectId))
                .Select(alert => new ExistingAlertRow
                {
                    BranchTag = UrgentBranch,
                    Id = alert.Id,
                    MemberId = alert.MemberId,
                    SubjectId = alert.SubjectId,
                    CreatedAtUtc = alert.CreatedAtUtc
                });
            query = urgent;
        }

        if (messageMembers.Length > 0)
        {
            IQueryable<ExistingAlertRow> unseen = db.Alerts
                .AsNoTracking()
                .Where(alert => !alert.IsSeen &&
                                alert.Kind == AlertKind.MessageReceived &&
                                messageMembers.Contains(alert.MemberId) &&
                                messageSubjects.Contains(alert.SubjectId))
                .Select(alert => new ExistingAlertRow
                {
                    BranchTag = UnseenMessageBranch,
                    Id = alert.Id,
                    MemberId = alert.MemberId,
                    SubjectId = alert.SubjectId,
                    CreatedAtUtc = alert.CreatedAtUtc
                });
            query = query is null ? unseen : query.Concat(unseen);
        }

        if (alertIds.Length > 0)
        {
            IQueryable<ExistingAlertRow> candidates = db.Alerts
                .AsNoTracking()
                .Where(alert => alertIds.Contains(alert.Id))
                .Select(alert => new ExistingAlertRow
                {
                    BranchTag = CandidateIdBranch,
                    Id = alert.Id,
                    MemberId = alert.MemberId,
                    SubjectId = alert.SubjectId,
                    CreatedAtUtc = alert.CreatedAtUtc
                });
            query = query is null ? candidates : query.Concat(candidates);
        }

        return query!;
    }

    private static Alert CreateUrgentSettlementStub(ExistingAlertRow row) => new()
    {
        Id = row.Id,
        MemberId = row.MemberId,
        Kind = default,
        SubjectId = row.SubjectId,
        Title = string.Empty,
        CreatedAtUtc = row.CreatedAtUtc,
        IsUrgent = false
    };

    private sealed class ExistingAlertRow
    {
        public int BranchTag { get; init; }
        public Guid Id { get; init; }
        public Guid MemberId { get; init; }
        public Guid SubjectId { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
    }

    private async Task ReceiveOneAsync(OutgoingAlert message, CancellationToken cancellationToken)
    {
        // Neither a message about an overdue item nor a suspension brings it back, and nor does asking for more time.
        if (SettlesUrgent(message.Kind))
            await db.Alerts
                .Where(alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.IsUrgent &&
                                alert.CreatedAtUtc < message.CreatedAtUtc)
                .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsUrgent, false), cancellationToken);
        // Nobody reads the alerts of a member who left.
        if (message.Kind is not { } kind || await members.FindAsync(message.MemberId, cancellationToken) is null)
            return;

        // A lively conversation makes one alert, not one for every message.
        if (kind == AlertKind.MessageReceived && await db.Alerts.AnyAsync(
                alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.Kind == kind &&
                         !alert.IsSeen,
                cancellationToken))
            return;

        Alert alert = CreateAlert(message, kind);
        QueuedAlertEmail? queued = emailSender.IsConfigured ? CreateQueuedEmail(alert) : null;
        db.Alerts.Add(alert);
        if (queued is not null)
            db.EmailQueue.Add(queued);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // Delivered before.
        }
        finally
        {
            db.Entry(alert).State = EntityState.Detached;
            if (queued is not null)
                db.Entry(queued).State = EntityState.Detached;
        }
    }

    // A claim can wait for its borrower's answer and for an answer to a question at the same time.
    private static bool SettlesUrgent(AlertKind? kind) =>
        kind is not (AlertKind.MessageReceived or AlertKind.MemberSuspended or AlertKind.ClaimQuestion or AlertKind.ClaimDisputed
            or AlertKind.ClaimChanged or AlertKind.MoreTimeAsked or AlertKind.MoreTimeDeclined);

    private static Alert CreateAlert(OutgoingAlert message, AlertKind kind) => new()
    {
        Id = message.AlertId,
        MemberId = message.MemberId,
        Kind = kind,
        SubjectId = message.SubjectId,
        Title = message.Title,
        ActorId = message.ActorId,
        CreatedAtUtc = message.CreatedAtUtc,
        IsUrgent = kind is AlertKind.RequestExpiring or AlertKind.LoanDueSoon or AlertKind.BorrowedOverdue
            or AlertKind.LentOverdue or AlertKind.ClaimRaised or AlertKind.ClaimQuestion
    };

    private static QueuedAlertEmail CreateQueuedEmail(Alert alert) => new()
    {
        Id = Guid.NewGuid(),
        AlertId = alert.Id,
        MemberId = alert.MemberId,
        Kind = alert.Kind,
        SubjectId = alert.SubjectId,
        Title = alert.Title,
        ActorId = alert.ActorId,
        CreatedAtUtc = alert.CreatedAtUtc,
        DueAtUtc = alert.CreatedAtUtc
    };

    /// <summary>Deletes every alert, queued alert email, and email preference of a member who left. Safe to repeat.</summary>
    public async Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.EmailQueue.Where(email => email.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        // Mail for someone else may still be waiting for delivery or a retry.
        await db.EmailQueue.Where(email => email.ActorId == memberId)
            .ExecuteUpdateAsync(set => set.SetProperty(email => email.ActorId, (Guid?)null), cancellationToken);
        await db.EmailPreferences.Where(preference => preference.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Alerts.Where(alert => alert.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Everything that is still urgent, newest first.</summary>
    public Task<List<Alert>> FindUrgentAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId && alert.IsUrgent)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id).ToListAsync(cancellationToken);

    /// <summary>One page of the other alerts, newest first.</summary>
    /// <param name="memberId">Whose alerts.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public async Task<(IReadOnlyList<Alert> Alerts, bool HasMore)> FindAsync(
        Guid memberId, int page, CancellationToken cancellationToken)
    {
        List<Alert> found = await db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId && !alert.IsUrgent)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    public Task<int> CountUnseenAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Alerts.CountAsync(alert => alert.MemberId == memberId && !alert.IsSeen, cancellationToken);

    /// <summary>The member's newest alerts for the header notifications dropdown.</summary>
    public Task<List<Alert>> FindRecentAsync(Guid memberId, int count, CancellationToken cancellationToken) =>
        db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id)
            .Take(count).ToListAsync(cancellationToken);

    /// <summary>Marks the member's own alerts as seen. IDs of anyone else's are ignored.</summary>
    public Task MarkSeenAsync(Guid memberId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        db.Alerts.Where(alert => alert.MemberId == memberId && ids.Contains(alert.Id) && !alert.IsSeen)
            .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsSeen, true), cancellationToken);
}
