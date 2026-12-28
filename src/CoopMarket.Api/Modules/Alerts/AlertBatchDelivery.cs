using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Delivers batches of outgoing alerts in bounded chunks while preserving single-alert semantics.</summary>
internal sealed class AlertBatchDelivery(AlertsDbContext db, IMemberDirectory members, IApiEmailSender emailSender)
{
    private const int MaxBatchSize = 200;
    private const int UrgentBranch = 1;
    private const int UnseenMessageBranch = 2;
    private const int CandidateIdBranch = 3;

    public async Task ReceiveBatchAsync(
        IReadOnlyList<OutgoingAlert> messages, Func<OutgoingAlert, CancellationToken, Task> receiveOneAsync,
        CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
            return;
        if (messages.Count <= MaxBatchSize)
        {
            await (messages.Count == 1
                ? receiveOneAsync(messages[0], cancellationToken)
                : ReceiveChunkAsync(messages, receiveOneAsync, cancellationToken));
            return;
        }

        foreach (OutgoingAlert[] chunk in messages.Chunk(MaxBatchSize))
            await (chunk.Length == 1
                ? receiveOneAsync(chunk[0], cancellationToken)
                : ReceiveChunkAsync(chunk, receiveOneAsync, cancellationToken));
    }

    private async Task ReceiveChunkAsync(
        IReadOnlyList<OutgoingAlert> messages, Func<OutgoingAlert, CancellationToken, Task> receiveOneAsync,
        CancellationToken cancellationToken)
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
            await SaveBatchWithFallbackAsync(messages, plan, receiveOneAsync, cancellationToken);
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
            [.. messageMemberIds], [.. messageSubjectIds], [.. candidateAlertIds]);
    }

    private static void RecordSettlingTime(
        OutgoingAlert message, Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> maxSettlingTime)
    {
        if (!AlertInbox.SettlesUrgent(message.Kind))
            return;

        var key = (message.MemberId, message.SubjectId);
        if (!maxSettlingTime.TryGetValue(key, out DateTimeOffset latest) || message.CreatedAtUtc > latest)
            maxSettlingTime[key] = message.CreatedAtUtc;
    }

    private async Task<List<Alert>> LoadExistingAlertsAsync(BatchInputs inputs, CancellationToken cancellationToken)
    {
        List<ExistingAlertRow> rows = await BuildExistingAlertsQuery(inputs).ToListAsync(cancellationToken);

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
        IReadOnlyList<Alert> existing, IReadOnlyDictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> maxSettlingTime)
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
        alert.IsUrgent && maxSettlingTime.TryGetValue((alert.MemberId, alert.SubjectId), out DateTimeOffset settledAt) &&
        alert.CreatedAtUtc < settledAt;

    internal static BatchPlan PlanBatchInserts(
        IReadOnlyList<OutgoingAlert> messages, IReadOnlyDictionary<Guid, string> presentMembers,
        ExistingAlertState existingState, bool queueEmails)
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

            Alert alert = AlertInbox.CreateAlert(message, kind);
            toInsert.Add(alert);
            emailsToInsert?.Add(AlertInbox.CreateQueuedEmail(alert));
            TrackUrgentAlert(alert, key, urgentInBatch);
        }

        return new BatchPlan(toInsert, emailsToInsert);
    }

    private static void SettleEarlierInBatchUrgent(
        OutgoingAlert message, (Guid MemberId, Guid SubjectId) key,
        Dictionary<(Guid MemberId, Guid SubjectId), List<Alert>> urgentInBatch)
    {
        if (!AlertInbox.SettlesUrgent(message.Kind) || !urgentInBatch.TryGetValue(key, out List<Alert>? earlierUrgent))
            return;

        foreach (Alert urgent in earlierUrgent)
            if (urgent.IsUrgent && urgent.CreatedAtUtc < message.CreatedAtUtc)
                urgent.IsUrgent = false;
    }

    private static bool TryGetInsertKind(
        OutgoingAlert message, (Guid MemberId, Guid SubjectId) key, IReadOnlyDictionary<Guid, string> presentMembers,
        ExistingAlertState existingState, out AlertKind kind)
    {
        kind = default;
        if (message.Kind is not { } candidateKind || !presentMembers.ContainsKey(message.MemberId))
            return false;
        if (!existingState.AlertIds.Add(message.AlertId))
            return false;
        if (candidateKind == AlertKind.MessageReceived && !existingState.UnseenMessages.Add(key))
            return false;

        kind = candidateKind;
        return true;
    }

    private static void TrackUrgentAlert(
        Alert alert, (Guid MemberId, Guid SubjectId) key, Dictionary<(Guid MemberId, Guid SubjectId), List<Alert>> urgentInBatch)
    {
        if (!alert.IsUrgent)
            return;

        if (!urgentInBatch.TryGetValue(key, out List<Alert>? list))
            urgentInBatch[key] = list = [];
        list.Add(alert);
    }

    private async Task SaveBatchWithFallbackAsync(
        IReadOnlyList<OutgoingAlert> messages, BatchPlan plan, Func<OutgoingAlert, CancellationToken, Task> receiveOneAsync,
        CancellationToken cancellationToken)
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
                await receiveOneAsync(message, cancellationToken);
        }
    }

    internal IQueryable<ExistingAlertRow> BuildExistingAlertsQuery(BatchInputs inputs)
    {
        IQueryable<ExistingAlertRow>? query = inputs.HasSettling
            ? ProjectExistingAlert(db.Alerts.AsNoTracking().Where(alert =>
                alert.IsUrgent && inputs.SettlingMembers.Contains(alert.MemberId) && inputs.SettlingSubjects.Contains(alert.SubjectId)),
                UrgentBranch)
            : null;

        if (inputs.HasMessages)
        {
            IQueryable<ExistingAlertRow> unseen = ProjectExistingAlert(db.Alerts.AsNoTracking().Where(alert =>
                !alert.IsSeen && alert.Kind == AlertKind.MessageReceived &&
                inputs.MessageMembers.Contains(alert.MemberId) && inputs.MessageSubjects.Contains(alert.SubjectId)),
                UnseenMessageBranch);
            query = query is null ? unseen : query.Concat(unseen);
        }

        if (inputs.HasCandidates)
        {
            IQueryable<ExistingAlertRow> candidates = ProjectExistingAlert(
                db.Alerts.AsNoTracking().Where(alert => inputs.AlertIds.Contains(alert.Id)), CandidateIdBranch);
            query = query is null ? candidates : query.Concat(candidates);
        }

        return query!;
    }

    private static IQueryable<ExistingAlertRow> ProjectExistingAlert(IQueryable<Alert> source, int branchTag) =>
        source.Select(alert => new ExistingAlertRow
        {
            BranchTag = branchTag, Id = alert.Id, MemberId = alert.MemberId, SubjectId = alert.SubjectId, CreatedAtUtc = alert.CreatedAtUtc
        });

    private static Alert CreateLookupStub(ExistingAlertRow row) => new()
    {
        Id = row.Id, MemberId = row.MemberId, SubjectId = row.SubjectId,
        Kind = row.BranchTag == UnseenMessageBranch ? AlertKind.MessageReceived : default,
        Title = string.Empty, CreatedAtUtc = row.CreatedAtUtc, IsUrgent = row.BranchTag == UrgentBranch
    };

    internal sealed class ExistingAlertRow
    {
        public int BranchTag { get; init; }
        public Guid Id { get; init; }
        public Guid MemberId { get; init; }
        public Guid SubjectId { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
    }

    internal sealed record BatchInputs(
        Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> MaxSettlingTime,
        Guid[] SettlingMembers, Guid[] SettlingSubjects, Guid[] MessageMembers, Guid[] MessageSubjects, Guid[] AlertIds)
    {
        public bool HasSettling => SettlingMembers.Length > 0;
        public bool HasMessages => MessageMembers.Length > 0;
        public bool HasCandidates => AlertIds.Length > 0;
        public bool HasWork => HasSettling || HasMessages || HasCandidates;
    }

    internal sealed record ExistingAlertState(HashSet<Guid> AlertIds, HashSet<(Guid MemberId, Guid SubjectId)> UnseenMessages);

    internal sealed record BatchPlan(List<Alert> Alerts, List<QueuedAlertEmail>? Emails);
}
