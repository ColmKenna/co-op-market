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

    [Theory]
    [InlineData(AlertKind.RequestReceived)]
    [InlineData(AlertKind.ItemReturned)]
    [InlineData(AlertKind.ReviewReceived)]
    [InlineData(AlertKind.ClaimRaised)]
    [InlineData(AlertKind.OrderReceived)]
    public void Should_ReturnTrue_When_OptionalAlertGroupIsDisabledForMember(AlertKind kind)
    {
        Guid memberId = Guid.NewGuid();
        Dictionary<Guid, AlertEmailPreference> preferences = new()
        {
            [memberId] = CreateAllDisabledPreferences(memberId)
        };

        Assert.True(AlertEmailDispatcher.IsOptedOut(kind, memberId, preferences));
    }

    [Theory]
    [InlineData(AlertKind.RequestReceived)]
    [InlineData(AlertKind.ItemReturned)]
    [InlineData(AlertKind.ReviewReceived)]
    [InlineData(AlertKind.ClaimRaised)]
    [InlineData(AlertKind.OrderReceived)]
    public void Should_ReturnFalse_When_MemberHasNoStoredPreferencesOrGroupIsEnabled(AlertKind kind)
    {
        Guid memberId = Guid.NewGuid();
        Dictionary<Guid, AlertEmailPreference> emptyPreferences = [];
        Dictionary<Guid, AlertEmailPreference> defaultPreferences = new()
        {
            [memberId] = new AlertEmailPreference { MemberId = memberId, UpdatedAtUtc = BaseTime }
        };

        Assert.False(AlertEmailDispatcher.IsOptedOut(kind, memberId, emptyPreferences));
        Assert.False(AlertEmailDispatcher.IsOptedOut(kind, memberId, defaultPreferences));
    }

    [Fact]
    public void Should_SuppressOnlyDisabledOptionalGroup_When_OtherGroupsRemainEnabled()
    {
        Guid memberId = Guid.NewGuid();
        Dictionary<Guid, AlertEmailPreference> preferences = new()
        {
            [memberId] = new AlertEmailPreference
            {
                MemberId = memberId,
                RequestsAndMessages = false,
                LoansAndReturns = true,
                ReviewsAndVouches = true,
                ReportsAndClaims = true,
                Business = true,
                UpdatedAtUtc = BaseTime
            }
        };

        Assert.True(AlertEmailDispatcher.IsOptedOut(AlertKind.RequestReceived, memberId, preferences));
        Assert.False(AlertEmailDispatcher.IsOptedOut(AlertKind.ItemReturned, memberId, preferences));
    }

    [Theory]
    [InlineData(AlertKind.DataDownloaded)]
    [InlineData(AlertKind.AccountSuspended)]
    [InlineData(AlertKind.AccountReinstated)]
    [InlineData(AlertKind.MemberSuspended)]
    [InlineData(AlertKind.WarningReceived)]
    [InlineData(AlertKind.OwnListingTakenDown)]
    [InlineData(AlertKind.VerificationApproved)]
    [InlineData(AlertKind.VerificationRejected)]
    [InlineData(AlertKind.VerificationExpired)]
    public void Should_NeverOptOutMandatoryAlertKinds_When_AllOptionalGroupsAreDisabled(AlertKind kind)
    {
        Guid memberId = Guid.NewGuid();
        Dictionary<Guid, AlertEmailPreference> preferences = new()
        {
            [memberId] = CreateAllDisabledPreferences(memberId)
        };

        Assert.False(AlertEmailDispatcher.IsOptedOut(kind, memberId, preferences));
    }

    [Theory]
    [InlineData(AlertKind.RequestReceived)]
    [InlineData(AlertKind.AccountSuspended)]
    public void Should_PruneDepartedMember_When_MemberHasNoActiveAccountId(AlertKind kind)
    {
        Guid departedMemberId = Guid.NewGuid();
        QueuedAlertEmail item = CreateQueuedEmail(departedMemberId, kind);
        Dictionary<Guid, AlertEmailPreference> preferences = [];
        Dictionary<Guid, string> accountIds = [];

        bool deliverable = AlertEmailDispatcher.TryGetDeliverableAccountId(
            item, preferences, accountIds, out string? accountId);

        Assert.False(deliverable);
        Assert.Null(accountId);
    }

    [Fact]
    public void Should_PruneOptedOutMember_When_ActiveMemberDisabledOptionalGroup()
    {
        Guid memberId = Guid.NewGuid();
        QueuedAlertEmail item = CreateQueuedEmail(memberId, AlertKind.RequestReceived);
        Dictionary<Guid, AlertEmailPreference> preferences = new()
        {
            [memberId] = CreateAllDisabledPreferences(memberId)
        };
        Dictionary<Guid, string> accountIds = new() { [memberId] = "acct-123" };

        bool deliverable = AlertEmailDispatcher.TryGetDeliverableAccountId(
            item, preferences, accountIds, out string? accountId);

        Assert.False(deliverable);
        Assert.Null(accountId);
    }

    [Theory]
    [InlineData(AlertKind.RequestReceived, false)]
    [InlineData(AlertKind.AccountSuspended, true)]
    public void Should_ReturnAccountId_When_MemberIsActiveAndAlertIsDeliverable(
        AlertKind kind, bool disableAllOptionalGroups)
    {
        Guid memberId = Guid.NewGuid();
        QueuedAlertEmail item = CreateQueuedEmail(memberId, kind);
        Dictionary<Guid, AlertEmailPreference> preferences = disableAllOptionalGroups
            ? new Dictionary<Guid, AlertEmailPreference> { [memberId] = CreateAllDisabledPreferences(memberId) }
            : [];
        Dictionary<Guid, string> accountIds = new() { [memberId] = "acct-123" };

        bool deliverable = AlertEmailDispatcher.TryGetDeliverableAccountId(
            item, preferences, accountIds, out string? accountId);

        Assert.True(deliverable);
        Assert.Equal("acct-123", accountId);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 15)]
    [InlineData(4, 20)]
    [InlineData(11, 55)]
    [InlineData(12, 60)]
    [InlineData(13, 60)]
    [InlineData(100, 60)]
    public void Should_CalculateLinearBackoffCappedAtSixtyMinutes_When_CalculateBackoffMinutesCalled(
        int attempts, int expectedMinutes)
    {
        Assert.Equal(expectedMinutes, AlertEmailDispatcher.CalculateBackoffMinutes(attempts));
    }

    [Fact]
    public void Should_ScheduleIncreasingBackoffAndDropAtMaxAttempts_When_ApplyDeliveryFailureCalled()
    {
        var clock = new FakeTimeProvider(BaseTime);
        QueuedAlertEmail item = CreateQueuedEmail(Guid.NewGuid(), AlertKind.RequestReceived, dueAtUtc: BaseTime);
        int[] expectedBackoffs = [5, 10, 15, 20];

        for (int index = 0; index < expectedBackoffs.Length; index++)
        {
            DateTimeOffset now = clock.GetUtcNow();
            bool shouldDrop = AlertEmailDispatcher.ApplyDeliveryFailure(item, now, out int backoffMinutes);

            Assert.False(shouldDrop);
            Assert.Equal(index + 1, item.Attempts);
            Assert.Equal(expectedBackoffs[index], backoffMinutes);
            Assert.Equal(now.AddMinutes(expectedBackoffs[index]), item.DueAtUtc);

            clock.Advance(TimeSpan.FromMinutes(backoffMinutes));
        }

        DateTimeOffset finalDueAt = item.DueAtUtc;
        bool dropped = AlertEmailDispatcher.ApplyDeliveryFailure(item, clock.GetUtcNow(), out int finalBackoff);

        Assert.True(dropped);
        Assert.Equal(AlertEmailDispatcher.MaxAttempts, item.Attempts);
        Assert.Equal(0, finalBackoff);
        Assert.Equal(finalDueAt, item.DueAtUtc);
    }

    private static AlertEmailPreference CreateAllDisabledPreferences(Guid memberId) => new()
    {
        MemberId = memberId,
        RequestsAndMessages = false,
        LoansAndReturns = false,
        ReviewsAndVouches = false,
        ReportsAndClaims = false,
        Business = false,
        UpdatedAtUtc = BaseTime
    };

    private static QueuedAlertEmail CreateQueuedEmail(
        Guid memberId, AlertKind kind, DateTimeOffset? dueAtUtc = null, int attempts = 0) => new()
    {
        Id = Guid.NewGuid(),
        AlertId = Guid.NewGuid(),
        MemberId = memberId,
        Kind = kind,
        SubjectId = Guid.NewGuid(),
        Title = "Ladder",
        CreatedAtUtc = BaseTime,
        DueAtUtc = dueAtUtc ?? BaseTime,
        Attempts = attempts
    };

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
