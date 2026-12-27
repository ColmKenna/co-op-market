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
        Dictionary<Guid, string> presentMembers = await FindPresentMembersAsync(messages, cancellationToken);
        BatchInputs inputs = CollectBatchInputs(messages, presentMembers);
        if (!inputs.HasWork)
            return;

        try
        {
            List<Alert> existing = await LoadExistingAlertsAsync(inputs, cancellationToken);
            ExistingAlertState existingState = ApplyExistingAlerts(existing, inputs.MaxSettlingTime);
            BatchPlan plan = PlanBatchInserts(messages, presentMembers, existingState, emailSender.IsConfigured);
            await SaveBatchWithFallbackAsync(messages, plan, cancellationToken);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private Task<Dictionary<Guid, string>> FindPresentMembersAsync(
        IReadOnlyList<OutgoingAlert> messages, CancellationToken cancellationToken)
    {
        Guid[] recipientIds = [.. messages.Where(message => message.Kind is not null).Select(message => message.MemberId).Distinct()];
        return recipientIds.Length > 0
            ? members.FindNamesAsync(recipientIds, cancellationToken)
            : Task.FromResult(new Dictionary<Guid, string>());
    }

    internal static BatchInputs CollectBatchInputs(
        IReadOnlyList<OutgoingAlert> messages, IReadOnlyDictionary<Guid, string> presentMembers)
    {
        var maxSettlingTime = new Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset>();
        var messageMemberIds = new HashSet<Guid>();
        var messageSubjectIds = new HashSet<Guid>();
        var candidateAlertIds = new HashSet<Guid>();

        foreach (OutgoingAlert message in messages)
        {
            RecordSettlingTime(message, maxSettlingTime);
            if (message.Kind is not { } kind || !presentMembers.ContainsKey(message.MemberId))
                continue;

            candidateAlertIds.Add(message.AlertId);
            if (kind == AlertKind.MessageReceived)
            {
                messageMemberIds.Add(message.MemberId);
                messageSubjectIds.Add(message.SubjectId);
            }
        }

        return new BatchInputs(
            maxSettlingTime,
            [.. maxSettlingTime.Keys.Select(key => key.MemberId).Distinct()],
            [.. maxSettlingTime.Keys.Select(key => key.SubjectId).Distinct()],
            [.. messageMemberIds],
            [.. messageSubjectIds],
            [.. candidateAlertIds]);
    }

    private static void RecordSettlingTime(
        OutgoingAlert message, Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> maxSettlingTime)
    {
        if (!SettlesUrgent(message.Kind))
            return;

        var key = (message.MemberId, message.SubjectId);
        if (!maxSettlingTime.TryGetValue(key, out DateTimeOffset latest) || message.CreatedAtUtc > latest)
            maxSettlingTime[key] = message.CreatedAtUtc;
    }

    private async Task<List<Alert>> LoadExistingAlertsAsync(BatchInputs inputs, CancellationToken cancellationToken)
    {
        List<ExistingAlertRow> rows = await BuildExistingAlertsQuery(
                inputs.SettlingMembers, inputs.SettlingSubjects, inputs.MessageMembers, inputs.MessageSubjects, inputs.AlertIds)
            .ToListAsync(cancellationToken);

        // A row can match more than one branch. Track only the urgent branch so
        // applying the settlement changes IsUrgent without overwriting other fields.
        var existing = new List<Alert>(rows.Count);
        foreach (ExistingAlertRow row in rows)
        {
            Alert alert = CreateLookupStub(row);
            if (row.BranchTag == UrgentBranch)
                db.Alerts.Attach(alert);
            existing.Add(alert);
        }
        return existing;
    }

    internal static ExistingAlertState ApplyExistingAlerts(
        IReadOnlyList<Alert> existing,
        IReadOnlyDictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> maxSettlingTime)
    {
        var existingAlertIds = new HashSet<Guid>();
        var unseenMessages = new HashSet<(Guid MemberId, Guid SubjectId)>();

        foreach (Alert alert in existing)
        {
            existingAlertIds.Add(alert.Id);
            if (ShouldSettleAlert(alert, maxSettlingTime))
                alert.IsUrgent = false;

            if (alert.Kind == AlertKind.MessageReceived && !alert.IsSeen)
                unseenMessages.Add((alert.MemberId, alert.SubjectId));
        }

        return new ExistingAlertState(existingAlertIds, unseenMessages);
    }

    private static bool ShouldSettleAlert(
        Alert alert, IReadOnlyDictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> maxSettlingTime) =>
        alert.IsUrgent &&
        maxSettlingTime.TryGetValue((alert.MemberId, alert.SubjectId), out DateTimeOffset settledAt) &&
        alert.CreatedAtUtc < settledAt;

    internal static BatchPlan PlanBatchInserts(
        IReadOnlyList<OutgoingAlert> messages,
        IReadOnlyDictionary<Guid, string> presentMembers,
        ExistingAlertState existingState,
        bool queueEmails)
    {
        var toInsert = new List<Alert>(messages.Count);
        List<QueuedAlertEmail>? emailsToInsert = queueEmails ? new List<QueuedAlertEmail>(messages.Count) : null;
        var urgentInBatch = new Dictionary<(Guid MemberId, Guid SubjectId), List<Alert>>();

        foreach (OutgoingAlert message in messages)
        {
            var key = (message.MemberId, message.SubjectId);
            SettleEarlierInBatchUrgent(message, key, urgentInBatch);

            if (!TryGetInsertKind(message, key, presentMembers, existingState, out AlertKind kind))
                continue;

            Alert alert = CreateAlert(message, kind);
            toInsert.Add(alert);
            emailsToInsert?.Add(CreateQueuedEmail(alert));
            TrackUrgentAlert(alert, key, urgentInBatch);
        }

        return new BatchPlan(toInsert, emailsToInsert);
    }

    private static void SettleEarlierInBatchUrgent(
        OutgoingAlert message,
        (Guid MemberId, Guid SubjectId) key,
        Dictionary<(Guid MemberId, Guid SubjectId), List<Alert>> urgentInBatch)
    {
        if (!SettlesUrgent(message.Kind) || !urgentInBatch.TryGetValue(key, out List<Alert>? earlierUrgent))
            return;

        foreach (Alert urgent in earlierUrgent)
            if (urgent.IsUrgent && urgent.CreatedAtUtc < message.CreatedAtUtc)
                urgent.IsUrgent = false;
    }

    private static bool TryGetInsertKind(
        OutgoingAlert message,
        (Guid MemberId, Guid SubjectId) key,
        IReadOnlyDictionary<Guid, string> presentMembers,
        ExistingAlertState existingState,
        out AlertKind kind)
    {
        if (message.Kind is not { } candidateKind || !presentMembers.ContainsKey(message.MemberId))
        {
            kind = default;
            return false;
        }

        if (!existingState.AlertIds.Add(message.AlertId))
        {
            kind = default;
            return false;
        }

        if (candidateKind == AlertKind.MessageReceived && !existingState.UnseenMessages.Add(key))
        {
            kind = default;
            return false;
        }

        kind = candidateKind;
        return true;
    }

    private static void TrackUrgentAlert(
        Alert alert,
        (Guid MemberId, Guid SubjectId) key,
        Dictionary<(Guid MemberId, Guid SubjectId), List<Alert>> urgentInBatch)
    {
        if (!alert.IsUrgent)
            return;

        if (!urgentInBatch.TryGetValue(key, out List<Alert>? list))
            urgentInBatch[key] = list = [];
        list.Add(alert);
    }

    private async Task SaveBatchWithFallbackAsync(
        IReadOnlyList<OutgoingAlert> messages, BatchPlan plan, CancellationToken cancellationToken)
    {
        if (plan.Alerts.Count > 0)
            db.Alerts.AddRange(plan.Alerts);
        if (plan.Emails is { Count: > 0 })
            db.EmailQueue.AddRange(plan.Emails);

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

    private static Alert CreateLookupStub(ExistingAlertRow row) => new()
    {
        Id = row.Id,
        MemberId = row.MemberId,
        Kind = row.BranchTag == UnseenMessageBranch ? AlertKind.MessageReceived : default,
        SubjectId = row.SubjectId,
        Title = string.Empty,
        CreatedAtUtc = row.CreatedAtUtc,
        IsUrgent = row.BranchTag == UrgentBranch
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
        await SettleEarlierUrgentAsync(message, cancellationToken);
        // Nobody reads the alerts of a member who left.
        if (message.Kind is not { } kind || await members.FindAsync(message.MemberId, cancellationToken) is null)
            return;

        // A lively conversation makes one alert, not one for every message.
        if (await HasUnseenMessageAlertAsync(message, kind, cancellationToken))
            return;

        await InsertSingleAlertAsync(message, kind, cancellationToken);
    }

    // Neither a message about an overdue item nor a suspension brings it back, and nor does asking for more time.
    private Task SettleEarlierUrgentAsync(OutgoingAlert message, CancellationToken cancellationToken) =>
        SettlesUrgent(message.Kind)
            ? db.Alerts
                .Where(alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.IsUrgent &&
                                alert.CreatedAtUtc < message.CreatedAtUtc)
                .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsUrgent, false), cancellationToken)
            : Task.CompletedTask;

    private Task<bool> HasUnseenMessageAlertAsync(OutgoingAlert message, AlertKind kind, CancellationToken cancellationToken) =>
        kind == AlertKind.MessageReceived
            ? db.Alerts.AnyAsync(
                alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.Kind == kind &&
                         !alert.IsSeen,
                cancellationToken)
            : Task.FromResult(false);

    private async Task InsertSingleAlertAsync(OutgoingAlert message, AlertKind kind, CancellationToken cancellationToken)
    {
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
    internal static bool SettlesUrgent(AlertKind? kind) =>
        kind is not (AlertKind.MessageReceived or AlertKind.MemberSuspended or AlertKind.ClaimQuestion or AlertKind.ClaimDisputed
            or AlertKind.ClaimChanged or AlertKind.MoreTimeAsked or AlertKind.MoreTimeDeclined);

    internal static Alert CreateAlert(OutgoingAlert message, AlertKind kind) => new()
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

    internal sealed record BatchInputs(
        Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> MaxSettlingTime,
        Guid[] SettlingMembers,
        Guid[] SettlingSubjects,
        Guid[] MessageMembers,
        Guid[] MessageSubjects,
        Guid[] AlertIds)
    {
        public bool HasSettling => SettlingMembers.Length > 0;
        public bool HasMessages => MessageMembers.Length > 0;
        public bool HasCandidates => AlertIds.Length > 0;
        public bool HasWork => HasSettling || HasMessages || HasCandidates;
    }

    internal sealed record ExistingAlertState(
        HashSet<Guid> AlertIds,
        HashSet<(Guid MemberId, Guid SubjectId)> UnseenMessages);

    internal sealed record BatchPlan(
        List<Alert> Alerts,
        List<QueuedAlertEmail>? Emails);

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
