using System.Data.Common;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberDepartureTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Should_KeepPauseDurationAt90DaysAndWarningLeadTimeAt14Days()
    {
        Assert.Equal(TimeSpan.FromDays(90), Departures.PauseDuration);
        Assert.Equal(TimeSpan.FromDays(14), Departures.WarningLeadTime);
    }

    [Fact]
    public void Should_RecordEndMetadataAndRequireReapply_When_SuspensionEnds()
    {
        DateTimeOffset startedAt = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset endedAt = new(2026, 6, 10, 15, 30, 0, TimeSpan.Zero);
        Suspension suspension = new()
        {
            Id = Guid.NewGuid(),
            MemberId = Guid.NewGuid(),
            Reason = "Policy violation",
            StartedBy = "admin-1",
            StartedAtUtc = startedAt
        };

        suspension.End("admin-2", endedAt);

        Assert.Equal("admin-2", suspension.EndedBy);
        Assert.Equal(endedAt, suspension.EndedAtUtc);
        Assert.True(suspension.MustApply);
    }

    [Theory]
    [InlineData("2026-07-01T23:30:00+00:00", "2 July 2026")]
    [InlineData("2026-01-15T12:00:00+00:00", "15 January 2026")]
    public void Should_FormatDeleteDateInIrelandTimeZone_When_FormatMessageCalled(string deleteAtIso, string expectedDate)
    {
        DateTimeOffset deleteAtUtc = DateTimeOffset.Parse(deleteAtIso);

        ApiEmailMessage message = DepartureWarningSender.FormatMessage(
            "member@coopmarket.test", deleteAtUtc, "https://coop-market.example/");

        Assert.Equal("member@coopmarket.test", message.To);
        Assert.Equal("Your paused coop-market account will be deleted soon", message.Subject);
        Assert.Contains($"permanently deleted on {expectedDate}.", message.Body);
        Assert.Contains("sign in at https://coop-market.example and choose Reopen", message.Body);
    }

    [Theory]
    [InlineData("https://coop-market.example/", "https://coop-market.example")]
    [InlineData("https://coop-market.example///", "https://coop-market.example")]
    [InlineData("https://coop-market.example", "https://coop-market.example")]
    public void Should_TrimTrailingSlashesFromWebsiteUrl_When_FormatMessageCalled(string websiteUrl, string expectedUrl)
    {
        ApiEmailMessage message = DepartureWarningSender.FormatMessage(
            "member@coopmarket.test", new DateTimeOffset(2026, 9, 15, 10, 0, 0, TimeSpan.Zero), websiteUrl);

        Assert.Contains($"sign in at {expectedUrl} and choose Reopen", message.Body);
        Assert.DoesNotContain($"{expectedUrl}/", message.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_MirrorEmailSenderConfiguration_When_IsConfiguredChecked(bool isConfigured)
    {
        await using MembersDbContext db = CreateDbContext(new RecordingDatabaseInterceptor());
        DepartureWarningSender sender = new(
            db,
            new FakeAccountDetails("member@coopmarket.test"),
            new FakeApiEmailSender(isConfigured),
            Options.Create(new ApiEmailOptions()),
            new FakeTimeProvider(BaseTime),
            new RecordingLogger<DepartureWarningSender>());

        Assert.Equal(isConfigured, sender.IsConfigured);
    }

    [Fact]
    public async Task Should_SendFormattedWarningEmailAndProceedToMarkSent_When_EmailPresent()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 1) // claims it
            .EnqueueNonQuery(affectedRows: 1); // marks it as sent
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        FakeAccountDetails accountDetails = new("alice@coopmarket.test");
        FakeApiEmailSender emailSender = new(isConfigured: true);
        RecordingLogger<DepartureWarningSender> logger = new();
        DepartureWarningSender sender = new(
            db,
            accountDetails,
            emailSender,
            Options.Create(new ApiEmailOptions { WebsiteUrl = "https://coop-market.example/" }),
            new FakeTimeProvider(BaseTime),
            logger);
        Departure departure = CreatePausedDeparture("account-1", new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero));

        await sender.SendWarningsAsync([departure], CancellationToken.None);

        Assert.Equal(["account-1"], accountDetails.RequestedAccountIds);
        ApiEmailMessage sent = Assert.Single(emailSender.SentMessages);
        Assert.Equal("alice@coopmarket.test", sent.To);
        Assert.Equal("Your paused coop-market account will be deleted soon", sent.Subject);
        Assert.Contains("2 July 2026", sent.Body);
        Assert.Contains("https://coop-market.example and choose Reopen", sent.Body);
        Assert.Equal(2, commands.NonQueryCommands.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_SkipEmailAndProceedToMarkSent_When_AccountEmailIsBlank(string? email)
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 1) // claims it
            .EnqueueNonQuery(affectedRows: 1); // marks it as sent
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        FakeAccountDetails accountDetails = new(email);
        FakeApiEmailSender emailSender = new(isConfigured: true);
        DepartureWarningSender sender = new(
            db,
            accountDetails,
            emailSender,
            Options.Create(new ApiEmailOptions { WebsiteUrl = "https://coop-market.example" }),
            new FakeTimeProvider(BaseTime),
            new RecordingLogger<DepartureWarningSender>());
        Departure departure = CreatePausedDeparture("account-blank", BaseTime.AddDays(10));

        await sender.SendWarningsAsync([departure], CancellationToken.None);

        Assert.Empty(emailSender.SentMessages);
        Assert.Equal(2, commands.NonQueryCommands.Count);
    }

    [Fact]
    public async Task Should_LogWarningAndNotMarkSent_When_EmailDeliveryThrows()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 1);
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        FakeAccountDetails accountDetails = new("alice@coopmarket.test");
        FakeApiEmailSender emailSender = new(isConfigured: true, onSend: (_, _) => throw new InvalidOperationException("SMTP down"));
        RecordingLogger<DepartureWarningSender> logger = new();
        DepartureWarningSender sender = new(
            db,
            accountDetails,
            emailSender,
            Options.Create(new ApiEmailOptions { WebsiteUrl = "https://coop-market.example" }),
            new FakeTimeProvider(BaseTime),
            logger);
        Departure departure = CreatePausedDeparture("account-err", BaseTime.AddDays(10));

        await sender.SendWarningsAsync([departure], CancellationToken.None);

        Assert.Single(commands.NonQueryCommands);
        (LogLevel Level, Exception? Exception, string Message) entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("account-err", entry.Message);
    }

    [Fact]
    public async Task Should_NotSend_When_AnotherCopyOfTheApiClaimedTheWarning()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 0);
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        FakeApiEmailSender emailSender = new(isConfigured: true);
        RecordingLogger<DepartureWarningSender> logger = new();
        DepartureWarningSender sender = new(
            db,
            new FakeAccountDetails("alice@coopmarket.test"),
            emailSender,
            Options.Create(new ApiEmailOptions { WebsiteUrl = "https://coop-market.example" }),
            new FakeTimeProvider(BaseTime),
            logger);

        await sender.SendWarningsAsync([CreatePausedDeparture("account-1", BaseTime.AddDays(10))], CancellationToken.None);

        Assert.Empty(emailSender.SentMessages);
        Assert.Empty(logger.Entries);
        Assert.Single(commands.NonQueryCommands);
    }

    [Fact]
    public async Task Should_PropagateCancellationWithoutLogging_When_TokenIsCancelled()
    {
        RecordingDatabaseInterceptor dbInterceptor = new();
        await using MembersDbContext db = CreateDbContext(dbInterceptor);
        FakeAccountDetails accountDetails = new(
            "alice@coopmarket.test",
            onGet: (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new AccountDetails("Alice", "alice@coopmarket.test", null, false, []));
            });
        FakeApiEmailSender emailSender = new(isConfigured: true);
        RecordingLogger<DepartureWarningSender> logger = new();
        DepartureWarningSender sender = new(
            db,
            accountDetails,
            emailSender,
            Options.Create(new ApiEmailOptions()),
            new FakeTimeProvider(BaseTime),
            logger);
        Departure departure = CreatePausedDeparture("account-cancel", BaseTime.AddDays(10));
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendWarningsAsync([departure], cts.Token));

        Assert.Empty(emailSender.SentMessages);
        Assert.Empty(logger.Entries);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    private static Departure CreatePausedDeparture(string accountId, DateTimeOffset deleteAtUtc) => new()
    {
        AccountId = accountId,
        MemberId = Guid.NewGuid(),
        StartedAtUtc = BaseTime.AddDays(-76),
        ConfirmedAtUtc = BaseTime.AddDays(-76),
        DeleteAtUtc = deleteAtUtc
    };

    private static MembersDbContext CreateDbContext(RecordingDatabaseInterceptor interceptor)
    {
        DbContextOptions<MembersDbContext> options = new DbContextOptionsBuilder<MembersDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        return new MembersDbContext(options);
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

    private sealed class FakeAccountDetails(
        string? email,
        Func<string, CancellationToken, Task<AccountDetails>>? onGet = null) : IAccountDetails
    {
        public List<string> RequestedAccountIds { get; } = [];

        public Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken)
        {
            RequestedAccountIds.Add(accountId);
            if (onGet is not null)
                return onGet(accountId, cancellationToken);

            return Task.FromResult(new AccountDetails("Member", email, null, false, []));
        }
    }

    private sealed class FakeApiEmailSender(
        bool isConfigured,
        Func<ApiEmailMessage, CancellationToken, Task>? onSend = null) : IApiEmailSender
    {
        public bool IsConfigured => isConfigured;
        public List<ApiEmailMessage> SentMessages { get; } = [];

        public Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken)
        {
            if (onSend is not null)
                return onSend(message, cancellationToken);

            SentMessages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
