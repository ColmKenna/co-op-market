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
        var inbox = new AlertInbox(db, members, new FakeEmailSender());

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
        var inbox = new AlertInbox(db, members, new FakeEmailSender());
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
        var inbox = new AlertInbox(db, members, new FakeEmailSender());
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
        var inbox = new AlertInbox(db, members, new FakeEmailSender());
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
        var inbox = new AlertInbox(db, members, new FakeEmailSender());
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
    public async Task Should_NotQueryDatabase_When_ReceiveOneAsyncGivenDepartedMemberAndNonSettlingKind()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        var inbox = new AlertInbox(db, members, new FakeEmailSender());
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
        var inbox = new AlertInbox(db, members, new FakeEmailSender());
        OutgoingAlert message = CreateOutgoing(Guid.NewGuid(), kind: null, Guid.NewGuid(), BaseTime);

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            inbox.ReceiveAsync(message, CancellationToken.None));

        Assert.Empty(members.FindCalls);
        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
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
