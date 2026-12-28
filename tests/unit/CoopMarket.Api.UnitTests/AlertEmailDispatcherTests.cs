using System.Data.Common;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class AlertEmailDispatcherTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Should_ReturnEarlyWithoutTouchingDatabaseOrDependencies_When_EmailSenderIsNotConfigured()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        var accountDetails = new FakeAccountDetails();
        var emailSender = new FakeEmailSender(isConfigured: false);
        var clock = new FakeTimeProvider(BaseTime);
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        var dispatcher = CreateDispatcher(db, members, accountDetails, emailSender, clock);

        await dispatcher.SendWaitingAsync(CancellationToken.None);

        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
        Assert.Empty(members.FindAccountIdsCalls);
        Assert.Empty(members.FindNamesCalls);
        Assert.Empty(accountDetails.RequestedAccountIds);
        Assert.Empty(emailSender.SentMessages);
    }

    [Fact]
    public async Task Should_QueryDatabaseForDueBatch_When_EmailSenderIsConfigured()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        var members = new FakeMemberDirectory();
        var accountDetails = new FakeAccountDetails();
        var emailSender = new FakeEmailSender(isConfigured: true);
        var clock = new FakeTimeProvider(BaseTime);
        await using AlertsDbContext db = CreateDbContext(dbInterceptor);
        var dispatcher = CreateDispatcher(db, members, accountDetails, emailSender, clock);

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            dispatcher.SendWaitingAsync(CancellationToken.None));

        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
        Assert.Empty(members.FindAccountIdsCalls);
        Assert.Empty(accountDetails.RequestedAccountIds);
    }

    [Fact]
    public void Should_PreserveExpectedBatchSizeAndMaxAttemptsConstants()
    {
        Assert.Equal(100, AlertEmailDispatcher.BatchSize);
        Assert.Equal(5, AlertEmailDispatcher.MaxAttempts);
    }

    private static AlertEmailDispatcher CreateDispatcher(
        AlertsDbContext db,
        IMemberDirectory members,
        IAccountDetails accountDetails,
        IApiEmailSender emailSender,
        TimeProvider clock) =>
        new(
            db,
            members,
            accountDetails,
            emailSender,
            Options.Create(new ApiEmailOptions { WebsiteUrl = "https://coop-market.example" }),
            clock,
            NullLogger<AlertEmailDispatcher>.Instance);

    private static AlertsDbContext CreateDbContext(RecordingDatabaseInterceptor interceptor)
    {
        DbContextOptions<AlertsDbContext> options = new DbContextOptionsBuilder<AlertsDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        return new AlertsDbContext(options);
    }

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
        public List<Guid[]> FindNamesCalls { get; } = [];
        public List<Guid[]> FindAccountIdsCalls { get; } = [];

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<MemberSummary?>(null);

        public Task<Dictionary<Guid, string>> FindNamesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            FindNamesCalls.Add([.. ids]);
            return Task.FromResult(new Dictionary<Guid, string>());
        }

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            FindAccountIdsCalls.Add([.. ids]);
            return Task.FromResult(new Dictionary<Guid, string>());
        }

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult<MemberSummary?>(null);
    }

    private sealed class FakeAccountDetails : IAccountDetails
    {
        public List<string> RequestedAccountIds { get; } = [];

        public Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken)
        {
            RequestedAccountIds.Add(accountId);
            return Task.FromResult(new AccountDetails("Member", "member@example.com", null, false, []));
        }
    }

    private sealed class FakeEmailSender(bool isConfigured) : IApiEmailSender
    {
        public bool IsConfigured => isConfigured;
        public List<ApiEmailMessage> SentMessages { get; } = [];

        public Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken)
        {
            SentMessages.Add(message);
            return Task.CompletedTask;
        }
    }
}
