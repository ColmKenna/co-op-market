using System.Data.Common;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CoopMarket.Api.UnitTests;

public sealed class AlertInboxTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Should_NotQueryMembersOrDatabase_When_ReceiveAsyncGivenEmptyBatch()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);

        await inbox.ReceiveAsync([], CancellationToken.None);

        Assert.Empty(members.FindNamesCalls);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_NotQueryDatabase_When_ReceiveAsyncGivenOnlyDepartedMembersAndNonSettlingKinds()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        Guid departedMemberId = Guid.NewGuid();
        OutgoingAlert[] messages =
        [
            CreateOutgoing(departedMemberId, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime),
            CreateOutgoing(departedMemberId, AlertKind.MemberSuspended, Guid.NewGuid(), BaseTime.AddMinutes(1))
        ];

        await inbox.ReceiveAsync(messages, CancellationToken.None);

        Guid[] lookup = Assert.Single(members.FindNamesCalls);
        Assert.Equal([departedMemberId], lookup);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_DeduplicateMemberIdsBeforeLookup_When_ReceiveAsyncGivenRepeatedRecipients()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        Guid memberA = Guid.NewGuid();
        Guid memberB = Guid.NewGuid();
        OutgoingAlert[] messages =
        [
            CreateOutgoing(memberA, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime),
            CreateOutgoing(memberB, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime),
            CreateOutgoing(memberA, AlertKind.MemberSuspended, Guid.NewGuid(), BaseTime.AddMinutes(1))
        ];

        await inbox.ReceiveAsync(messages, CancellationToken.None);

        Guid[] lookup = Assert.Single(members.FindNamesCalls);
        Assert.Equal(2, lookup.Length);
        Assert.Contains(memberA, lookup);
        Assert.Contains(memberB, lookup);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_SkipMemberLookupAndQueryDatabase_When_ReceiveAsyncGivenOnlyNullKindSettlement()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        OutgoingAlert[] messages =
        [
            CreateOutgoing(Guid.NewGuid(), kind: null, Guid.NewGuid(), BaseTime)
        ];

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            inbox.ReceiveAsync(messages, CancellationToken.None));

        Assert.Empty(members.FindNamesCalls);
        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_SplitIntoChunksOf200_When_ReceiveAsyncGivenMoreThan200Messages()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        OutgoingAlert[] messages =
        [
            .. Enumerable.Range(0, 205).Select(index =>
                CreateOutgoing(Guid.NewGuid(), AlertKind.MessageReceived, Guid.NewGuid(), BaseTime.AddSeconds(index)))
        ];

        await inbox.ReceiveAsync(messages, CancellationToken.None);

        Assert.Equal(2, members.FindNamesCalls.Count);
        Assert.Equal(200, members.FindNamesCalls[0].Length);
        Assert.Equal(5, members.FindNamesCalls[1].Length);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_DelegateToSingleAlertPath_When_ReceiveAsyncGivenSingleMessageBatch()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        Guid departedMemberId = Guid.NewGuid();
        OutgoingAlert[] messages =
        [
            CreateOutgoing(departedMemberId, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime)
        ];

        await inbox.ReceiveAsync(messages, CancellationToken.None);

        Assert.Empty(members.FindNamesCalls);
        Guid lookedUp = Assert.Single(members.FindCalls);
        Assert.Equal(departedMemberId, lookedUp);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_UseBatchPathForFullChunkAndSinglePathForTrailingItem_When_ReceiveAsyncGiven201Messages()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        Guid trailingMemberId = Guid.NewGuid();
        OutgoingAlert[] messages =
        [
            .. Enumerable.Range(0, 200).Select(index =>
                CreateOutgoing(Guid.NewGuid(), AlertKind.MessageReceived, Guid.NewGuid(), BaseTime.AddSeconds(index))),
            CreateOutgoing(trailingMemberId, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime.AddSeconds(200))
        ];

        await inbox.ReceiveAsync(messages, CancellationToken.None);

        Guid[] batchLookup = Assert.Single(members.FindNamesCalls);
        Assert.Equal(200, batchLookup.Length);
        Guid singleLookup = Assert.Single(members.FindCalls);
        Assert.Equal(trailingMemberId, singleLookup);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_QueryDatabase_When_ReceiveAsyncGivenMultiItemBatchWithPresentMember()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        Guid presentMemberId = Guid.NewGuid();
        members.Add(presentMemberId, "Alice");
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        OutgoingAlert[] messages =
        [
            CreateOutgoing(presentMemberId, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime),
            CreateOutgoing(presentMemberId, AlertKind.ListingChanged, Guid.NewGuid(), BaseTime.AddMinutes(1))
        ];

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            inbox.ReceiveAsync(messages, CancellationToken.None));

        Guid[] lookup = Assert.Single(members.FindNamesCalls);
        Assert.Equal([presentMemberId], lookup);
        Assert.Empty(members.FindCalls);
        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_NotQueryDatabase_When_ReceiveOneAsyncGivenDepartedMemberAndNonSettlingKind()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        Guid departedMemberId = Guid.NewGuid();
        OutgoingAlert message = CreateOutgoing(departedMemberId, AlertKind.MessageReceived, Guid.NewGuid(), BaseTime);

        await inbox.ReceiveAsync(message, CancellationToken.None);

        Guid lookedUp = Assert.Single(members.FindCalls);
        Assert.Equal(departedMemberId, lookedUp);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_QueryDatabaseForSettlementAndSkipMemberLookup_When_ReceiveOneAsyncGivenNullKind()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        AlertInbox inbox = CreateInbox(db, members);
        OutgoingAlert message = CreateOutgoing(Guid.NewGuid(), kind: null, Guid.NewGuid(), BaseTime);

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            inbox.ReceiveAsync(message, CancellationToken.None));

        Assert.Empty(members.FindCalls);
        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
    }

    [Theory]
    [InlineData(AlertKind.MessageReceived)]
    [InlineData(AlertKind.MemberSuspended)]
    [InlineData(AlertKind.ClaimQuestion)]
    [InlineData(AlertKind.ClaimDisputed)]
    [InlineData(AlertKind.ClaimChanged)]
    [InlineData(AlertKind.MoreTimeAsked)]
    [InlineData(AlertKind.MoreTimeDeclined)]
    public void Should_NotSettleUrgent_When_AlertKindIsNonSettling(AlertKind kind)
    {
        Assert.False(AlertInbox.SettlesUrgent(kind));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AlertKind.RequestExpired)]
    [InlineData(AlertKind.ItemReturned)]
    [InlineData(AlertKind.ClaimSettled)]
    [InlineData(AlertKind.ListingChanged)]
    [InlineData(AlertKind.RequestExpiring)]
    public void Should_SettleUrgent_When_AlertKindIsNullOrSettling(AlertKind? kind)
    {
        Assert.True(AlertInbox.SettlesUrgent(kind));
    }

    [Theory]
    [InlineData(AlertKind.RequestExpiring)]
    [InlineData(AlertKind.LoanDueSoon)]
    [InlineData(AlertKind.BorrowedOverdue)]
    [InlineData(AlertKind.LentOverdue)]
    [InlineData(AlertKind.ClaimRaised)]
    [InlineData(AlertKind.ClaimQuestion)]
    public void Should_MarkAlertUrgent_When_CreateAlertGivenUrgentKind(AlertKind kind)
    {
        OutgoingAlert message = CreateOutgoing(Guid.NewGuid(), kind, Guid.NewGuid(), BaseTime);

        Alert alert = AlertInbox.CreateAlert(message, kind);

        Assert.True(alert.IsUrgent);
    }

    [Theory]
    [InlineData(AlertKind.MessageReceived)]
    [InlineData(AlertKind.ListingChanged)]
    [InlineData(AlertKind.RequestExpired)]
    [InlineData(AlertKind.ItemReturned)]
    [InlineData(AlertKind.ClaimSettled)]
    public void Should_MarkAlertNonUrgentAndCopyFields_When_CreateAlertGivenNonUrgentKind(AlertKind kind)
    {
        Guid alertId = Guid.NewGuid();
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        Guid actorId = Guid.NewGuid();
        OutgoingAlert message = CreateOutgoing(memberId, kind, subjectId, BaseTime, alertId, "Ladder", actorId);

        Alert alert = AlertInbox.CreateAlert(message, kind);

        Assert.False(alert.IsUrgent);
        Assert.Equal(alertId, alert.Id);
        Assert.Equal(memberId, alert.MemberId);
        Assert.Equal(kind, alert.Kind);
        Assert.Equal(subjectId, alert.SubjectId);
        Assert.Equal("Ladder", alert.Title);
        Assert.Equal(actorId, alert.ActorId);
        Assert.Equal(BaseTime, alert.CreatedAtUtc);
    }

    [Fact]
    public void Should_RecordLatestSettlingTimestamp_When_CollectBatchInputsGivenMultipleMessagesForSameSubject()
    {
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        DateTimeOffset t1 = BaseTime;
        DateTimeOffset t2 = BaseTime.AddMinutes(1);
        DateTimeOffset t3 = BaseTime.AddMinutes(2);
        DateTimeOffset t4 = BaseTime.AddMinutes(3);
        OutgoingAlert[] messages =
        [
            CreateOutgoing(memberId, AlertKind.RequestExpired, subjectId, t2),
            CreateOutgoing(memberId, AlertKind.ListingChanged, subjectId, t1),
            CreateOutgoing(memberId, kind: null, subjectId, t3),
            CreateOutgoing(memberId, AlertKind.MessageReceived, subjectId, t4)
        ];

        AlertBatchDelivery.BatchInputs inputs = AlertBatchDelivery.CollectBatchInputs(
            messages, new Dictionary<Guid, string> { [memberId] = "Alice" });

        Assert.True(inputs.HasSettling);
        Assert.Equal(t3, inputs.MaxSettlingTime[(memberId, subjectId)]);
        Assert.Equal([memberId], inputs.SettlingMembers);
        Assert.Equal([subjectId], inputs.SettlingSubjects);
    }

    [Fact]
    public void Should_RecordNullKindSettlementWithoutCandidateIds_When_CollectBatchInputsGivenNullKind()
    {
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        OutgoingAlert[] messages = [CreateOutgoing(memberId, kind: null, subjectId, BaseTime)];

        AlertBatchDelivery.BatchInputs inputs = AlertBatchDelivery.CollectBatchInputs(
            messages, new Dictionary<Guid, string> { [memberId] = "Alice" });

        Assert.True(inputs.HasWork);
        Assert.True(inputs.HasSettling);
        Assert.False(inputs.HasMessages);
        Assert.False(inputs.HasCandidates);
        Assert.Empty(inputs.AlertIds);
    }

    [Fact]
    public void Should_ExcludeDepartedMembersFromCandidatesAndMessages_When_CollectBatchInputsGivenMixedMembers()
    {
        Guid presentMember = Guid.NewGuid();
        Guid departedMember = Guid.NewGuid();
        Guid presentSubject = Guid.NewGuid();
        Guid departedSubject = Guid.NewGuid();
        OutgoingAlert presentMessage = CreateOutgoing(presentMember, AlertKind.MessageReceived, presentSubject, BaseTime);
        OutgoingAlert departedMessage = CreateOutgoing(departedMember, AlertKind.MessageReceived, departedSubject, BaseTime);

        AlertBatchDelivery.BatchInputs inputs = AlertBatchDelivery.CollectBatchInputs(
            [presentMessage, departedMessage],
            new Dictionary<Guid, string> { [presentMember] = "Alice" });

        Assert.False(inputs.HasSettling);
        Assert.True(inputs.HasMessages);
        Assert.True(inputs.HasCandidates);
        Assert.Equal([presentMessage.AlertId], inputs.AlertIds);
        Assert.Equal([presentMember], inputs.MessageMembers);
        Assert.Equal([presentSubject], inputs.MessageSubjects);
    }

    [Fact]
    public void Should_SettleOnlyStrictlyEarlierUrgentAlertsAndTrackUnseenMessages_When_ApplyExistingAlertsCalled()
    {
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        Guid unseenSubject = Guid.NewGuid();
        Guid seenSubject = Guid.NewGuid();
        DateTimeOffset t0 = BaseTime;
        DateTimeOffset t1 = BaseTime.AddMinutes(1);
        DateTimeOffset t2 = BaseTime.AddMinutes(2);

        Alert earlierUrgent = CreateAlertEntity(memberId, AlertKind.RequestExpiring, subjectId, t0, isUrgent: true);
        Alert equalTimeUrgent = CreateAlertEntity(memberId, AlertKind.RequestExpiring, subjectId, t1, isUrgent: true);
        Alert laterUrgent = CreateAlertEntity(memberId, AlertKind.RequestExpiring, subjectId, t2, isUrgent: true);
        Alert unseenMessage = CreateAlertEntity(memberId, AlertKind.MessageReceived, unseenSubject, t0, isSeen: false);
        Alert seenMessage = CreateAlertEntity(memberId, AlertKind.MessageReceived, seenSubject, t0, isSeen: true);
        Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> maxSettlingTime = new()
        {
            [(memberId, subjectId)] = t1
        };

        AlertBatchDelivery.ExistingAlertState state = AlertBatchDelivery.ApplyExistingAlerts(
            [earlierUrgent, equalTimeUrgent, laterUrgent, unseenMessage, seenMessage],
            maxSettlingTime);

        Assert.False(earlierUrgent.IsUrgent);
        Assert.True(equalTimeUrgent.IsUrgent);
        Assert.True(laterUrgent.IsUrgent);
        Assert.Equal(5, state.AlertIds.Count);
        Assert.Contains((memberId, unseenSubject), state.UnseenMessages);
        Assert.DoesNotContain((memberId, seenSubject), state.UnseenMessages);
    }

    [Fact]
    public void Should_SettleEarlierInBatchUrgentOnlyWhenStrictlyEarlierAndSettling_When_PlanBatchInsertsCalled()
    {
        Guid memberId = Guid.NewGuid();
        Guid settledSubject = Guid.NewGuid();
        Guid nullSettledSubject = Guid.NewGuid();
        Guid equalTimeSubject = Guid.NewGuid();
        Guid outOfOrderSubject = Guid.NewGuid();
        Guid nonSettlingSubject = Guid.NewGuid();
        DateTimeOffset t1 = BaseTime;
        DateTimeOffset t2 = BaseTime.AddMinutes(1);

        Guid settledUrgentId = Guid.NewGuid();
        Guid nullSettledUrgentId = Guid.NewGuid();
        Guid equalTimeUrgentId = Guid.NewGuid();
        Guid outOfOrderUrgentId = Guid.NewGuid();
        Guid nonSettlingUrgentId = Guid.NewGuid();

        OutgoingAlert[] messages =
        [
            CreateOutgoing(memberId, AlertKind.RequestExpiring, settledSubject, t1, settledUrgentId),
            CreateOutgoing(memberId, AlertKind.RequestExpired, settledSubject, t2),
            CreateOutgoing(memberId, AlertKind.LoanDueSoon, nullSettledSubject, t1, nullSettledUrgentId),
            CreateOutgoing(memberId, kind: null, nullSettledSubject, t2),
            CreateOutgoing(memberId, AlertKind.RequestExpiring, equalTimeSubject, t2, equalTimeUrgentId),
            CreateOutgoing(memberId, AlertKind.RequestExpired, equalTimeSubject, t2),
            CreateOutgoing(memberId, AlertKind.RequestExpiring, outOfOrderSubject, t2, outOfOrderUrgentId),
            CreateOutgoing(memberId, AlertKind.RequestExpired, outOfOrderSubject, t1),
            CreateOutgoing(memberId, AlertKind.RequestExpiring, nonSettlingSubject, t1, nonSettlingUrgentId),
            CreateOutgoing(memberId, AlertKind.MessageReceived, nonSettlingSubject, t2)
        ];

        AlertBatchDelivery.BatchPlan plan = AlertBatchDelivery.PlanBatchInserts(
            messages,
            new Dictionary<Guid, string> { [memberId] = "Alice" },
            new AlertBatchDelivery.ExistingAlertState([], []),
            queueEmails: false);

        Assert.Equal(9, plan.Alerts.Count);
        Assert.False(plan.Alerts.Single(a => a.Id == settledUrgentId).IsUrgent);
        Assert.False(plan.Alerts.Single(a => a.Id == nullSettledUrgentId).IsUrgent);
        Assert.True(plan.Alerts.Single(a => a.Id == equalTimeUrgentId).IsUrgent);
        Assert.True(plan.Alerts.Single(a => a.Id == outOfOrderUrgentId).IsUrgent);
        Assert.True(plan.Alerts.Single(a => a.Id == nonSettlingUrgentId).IsUrgent);
    }

    [Fact]
    public void Should_SuppressDuplicateUnseenMessages_When_PlanBatchInsertsCalled()
    {
        Guid memberId = Guid.NewGuid();
        Guid existingUnseenSubject = Guid.NewGuid();
        Guid newSubject = Guid.NewGuid();
        Guid firstNewId = Guid.NewGuid();
        Guid listingChangedId = Guid.NewGuid();

        OutgoingAlert[] messages =
        [
            CreateOutgoing(memberId, AlertKind.MessageReceived, existingUnseenSubject, BaseTime),
            CreateOutgoing(memberId, AlertKind.ListingChanged, existingUnseenSubject, BaseTime, listingChangedId),
            CreateOutgoing(memberId, AlertKind.MessageReceived, newSubject, BaseTime, firstNewId),
            CreateOutgoing(memberId, AlertKind.MessageReceived, newSubject, BaseTime.AddMinutes(1))
        ];

        AlertBatchDelivery.BatchPlan plan = AlertBatchDelivery.PlanBatchInserts(
            messages,
            new Dictionary<Guid, string> { [memberId] = "Alice" },
            new AlertBatchDelivery.ExistingAlertState([], [(memberId, existingUnseenSubject)]),
            queueEmails: false);

        Assert.Equal([listingChangedId, firstNewId], plan.Alerts.Select(a => a.Id));
    }

    [Fact]
    public void Should_SkipDuplicateAlertIdsAndDepartedMembers_When_PlanBatchInsertsCalled()
    {
        Guid presentMember = Guid.NewGuid();
        Guid departedMember = Guid.NewGuid();
        Guid existingId = Guid.NewGuid();
        Guid duplicateInBatchId = Guid.NewGuid();

        OutgoingAlert[] messages =
        [
            CreateOutgoing(presentMember, AlertKind.ListingChanged, Guid.NewGuid(), BaseTime, existingId, "Existing"),
            CreateOutgoing(presentMember, AlertKind.ListingChanged, Guid.NewGuid(), BaseTime, duplicateInBatchId, "First"),
            CreateOutgoing(presentMember, AlertKind.ListingChanged, Guid.NewGuid(), BaseTime.AddMinutes(1), duplicateInBatchId, "Second"),
            CreateOutgoing(departedMember, AlertKind.ListingRemoved, Guid.NewGuid(), BaseTime, title: "Departed")
        ];

        AlertBatchDelivery.BatchPlan plan = AlertBatchDelivery.PlanBatchInserts(
            messages,
            new Dictionary<Guid, string> { [presentMember] = "Alice" },
            new AlertBatchDelivery.ExistingAlertState([existingId], []),
            queueEmails: false);

        Alert inserted = Assert.Single(plan.Alerts);
        Assert.Equal(duplicateInBatchId, inserted.Id);
        Assert.Equal("First", inserted.Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Should_QueueEmailsOnlyWhenConfigured_When_PlanBatchInsertsCalled(bool queueEmails)
    {
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        Guid actorId = Guid.NewGuid();
        Guid alertId = Guid.NewGuid();
        OutgoingAlert[] messages =
        [
            CreateOutgoing(memberId, AlertKind.ListingChanged, subjectId, BaseTime, alertId, "Saw", actorId)
        ];

        AlertBatchDelivery.BatchPlan plan = AlertBatchDelivery.PlanBatchInserts(
            messages,
            new Dictionary<Guid, string> { [memberId] = "Alice" },
            new AlertBatchDelivery.ExistingAlertState([], []),
            queueEmails);

        Assert.Single(plan.Alerts);
        if (!queueEmails)
        {
            Assert.Null(plan.Emails);
            return;
        }

        Assert.NotNull(plan.Emails);
        QueuedAlertEmail queued = Assert.Single(plan.Emails);
        Assert.Equal(alertId, queued.AlertId);
        Assert.Equal(memberId, queued.MemberId);
        Assert.Equal(AlertKind.ListingChanged, queued.Kind);
        Assert.Equal(subjectId, queued.SubjectId);
        Assert.Equal("Saw", queued.Title);
        Assert.Equal(actorId, queued.ActorId);
        Assert.Equal(BaseTime, queued.CreatedAtUtc);
        Assert.Equal(BaseTime, queued.DueAtUtc);
    }

    [Fact]
    public async Task Should_ComposeUnionAllWithAllActiveBranches_When_BuildExistingAlertsQueryGivenAllInputs()
    {
        await using AlertsDbContext db = CreateDbContext(new RecordingDatabaseInterceptor());
        var delivery = new AlertBatchDelivery(db, new FakeMemberDirectory(), new FakeEmailSender());
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        var inputs = new AlertBatchDelivery.BatchInputs(
            new Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> { [(memberId, subjectId)] = BaseTime },
            [memberId],
            [subjectId],
            [memberId],
            [subjectId],
            [Guid.NewGuid()]);

        string sql = delivery.BuildExistingAlertsQuery(inputs).ToQueryString();

        Assert.Contains("UNION ALL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" OR ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Title]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[ActorId]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[IsUrgent] = CAST(1 AS bit)", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[IsSeen] = CAST(0 AS bit)", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_OmitUnseenMessageBranch_When_BuildExistingAlertsQueryGivenSettlingAndCandidatesOnly()
    {
        await using AlertsDbContext db = CreateDbContext(new RecordingDatabaseInterceptor());
        var delivery = new AlertBatchDelivery(db, new FakeMemberDirectory(), new FakeEmailSender());
        Guid memberId = Guid.NewGuid();
        Guid subjectId = Guid.NewGuid();
        var inputs = new AlertBatchDelivery.BatchInputs(
            new Dictionary<(Guid MemberId, Guid SubjectId), DateTimeOffset> { [(memberId, subjectId)] = BaseTime },
            [memberId],
            [subjectId],
            [],
            [],
            [Guid.NewGuid()]);

        string sql = delivery.BuildExistingAlertsQuery(inputs).ToQueryString();

        Assert.Contains("UNION ALL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" OR ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[IsUrgent] = CAST(1 AS bit)", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[IsSeen]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Title]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[ActorId]", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_EmitSingleBranchWithoutUnionAll_When_BuildExistingAlertsQueryGivenCandidatesOnly()
    {
        await using AlertsDbContext db = CreateDbContext(new RecordingDatabaseInterceptor());
        var delivery = new AlertBatchDelivery(db, new FakeMemberDirectory(), new FakeEmailSender());
        var inputs = new AlertBatchDelivery.BatchInputs([], [], [], [], [], [Guid.NewGuid()]);

        string sql = delivery.BuildExistingAlertsQuery(inputs).ToQueryString();

        Assert.DoesNotContain("UNION ALL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" OR ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[IsUrgent]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[IsSeen]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Title]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[ActorId]", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static Alert CreateAlertEntity(
        Guid memberId,
        AlertKind kind,
        Guid subjectId,
        DateTimeOffset createdAtUtc,
        bool isUrgent = false,
        bool isSeen = false) => new()
    {
        Id = Guid.NewGuid(),
        MemberId = memberId,
        Kind = kind,
        SubjectId = subjectId,
        Title = "Alert",
        CreatedAtUtc = createdAtUtc,
        IsUrgent = isUrgent,
        IsSeen = isSeen
    };

    private static AlertInbox CreateInbox(AlertsDbContext db, IMemberDirectory members)
    {
        var emailSender = new FakeEmailSender();
        return new AlertInbox(db, members, emailSender, new AlertBatchDelivery(db, members, emailSender));
    }

    private static AlertsDbContext CreateDbContext(RecordingDatabaseInterceptor interceptor)
    {
        DbContextOptions<AlertsDbContext> options = new DbContextOptionsBuilder<AlertsDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        return new AlertsDbContext(options);
    }

    private static OutgoingAlert CreateOutgoing(
        Guid memberId,
        AlertKind? kind,
        Guid subjectId,
        DateTimeOffset createdAtUtc,
        Guid? alertId = null,
        string title = "Alert",
        Guid? actorId = null) => new()
    {
        AlertId = alertId ?? Guid.NewGuid(),
        MemberId = memberId,
        Kind = kind,
        SubjectId = subjectId,
        Title = title,
        ActorId = actorId,
        CreatedAtUtc = createdAtUtc
    };

    private sealed class DatabaseAccessInterceptedException() : InvalidOperationException("Intercepted database access.");

    private sealed class RecordingDatabaseInterceptor : DbConnectionInterceptor
    {
        private int _databaseAttempts;

        public int DatabaseAttempts => Volatile.Read(ref _databaseAttempts);

        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new DatabaseAccessInterceptedException();
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new DatabaseAccessInterceptedException();
        }
    }

    private sealed class FakeMemberDirectory : IMemberDirectory
    {
        private readonly Dictionary<Guid, MemberSummary> _members = [];

        public List<Guid[]> FindNamesCalls { get; } = [];
        public List<Guid> FindCalls { get; } = [];

        public void Add(Guid id, string displayName) =>
            _members[id] = new MemberSummary(id, displayName, Area: null);

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken)
        {
            FindCalls.Add(id);
            return Task.FromResult(_members.GetValueOrDefault(id));
        }

        public Task<Dictionary<Guid, string>> FindNamesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            FindNamesCalls.Add([.. ids]);
            Dictionary<Guid, string> found = [];
            foreach (Guid id in ids)
                if (_members.TryGetValue(id, out MemberSummary? summary))
                    found[id] = summary.DisplayName;
            return Task.FromResult(found);
        }

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult<MemberSummary?>(null);
    }

    private sealed class FakeEmailSender(bool isConfigured = false) : IApiEmailSender
    {
        public bool IsConfigured => isConfigured;

        public Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
