using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class DepartureLifecycleTests
{
    private static readonly Guid MemberId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public async Task Should_ReturnNotPaused_When_ReopenCalledWithoutPause()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(EmptyDeparturesTable());
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        Departures departures = CreateDepartures(db);

        ReopenResult result = await departures.ReopenAsync("alice", CancellationToken.None);

        Assert.Equal(ReopenResult.NotPaused, result);
        Assert.Single(commands.Commands);
    }

    [Fact]
    public async Task Should_ReturnNotPaused_When_ReopenCalledAfterDeleteDateElapsed()
    {
        Departure expiredPause = new()
        {
            AccountId = "alice",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddDays(-91),
            ConfirmedAtUtc = BaseTime.AddDays(-91),
            DeleteAtUtc = BaseTime.AddDays(-1)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(DeparturesTable(expiredPause))
            .EnqueueNonQuery(affectedRows: 0);
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        Departures departures = CreateDepartures(db);

        ReopenResult result = await departures.ReopenAsync("alice", CancellationToken.None);

        Assert.Equal(ReopenResult.NotPaused, result);
        Assert.Single(commands.NonQueryCommands);
    }

    [Fact]
    public async Task Should_ReturnUnfinished_When_StartPauseCalledDuringImmediateDeletion()
    {
        Departure immediateDeletion = new()
        {
            AccountId = "alice",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddMinutes(-2),
            ConfirmedAtUtc = BaseTime.AddMinutes(-2),
            DeleteAtUtc = null
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(DeparturesTable(immediateDeletion));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        Departures departures = CreateDepartures(db);

        DepartureResult result = await departures.StartPauseAsync("alice", CancellationToken.None);

        Assert.Equal(DepartureResult.Unfinished, result);
        Assert.Single(commands.Commands);
    }

    [Fact]
    public async Task Should_SkipWarnings_When_EmailSenderNotConfigured()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 0) // PurgeFinishedAsync
            .EnqueueReader(EmptyDeparturesTable()) // ConfirmInterruptedAsync
            .EnqueueReader(EmptyDeparturesTable()); // EraseDueAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        StubApiEmailSender emailSender = new(isConfigured: false);
        DepartureHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, emailSender: emailSender);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        Assert.Empty(emailSender.SentMessages);
        // 3 commands total: purge + unconfirmed + due; warning query is skipped when unconfigured.
        Assert.Equal(3, commands.Commands.Count);
    }

    [Fact]
    public async Task Should_LogWarning_When_UnconfirmedDepartureFailsWithinLateThreshold()
    {
        Departure recentUnconfirmed = new()
        {
            AccountId = "bob",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddHours(-2)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 0) // PurgeFinishedAsync
            .EnqueueReader(DeparturesTable(recentUnconfirmed)) // ConfirmInterruptedAsync
            .EnqueueReader(EmptyDeparturesTable()); // EraseDueAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        RecordingLogger<DepartureHousekeeping> logger = new();
        StubOrderingDirectory ordering = new(
            onHasUnfinished: (_, _) => throw new InvalidOperationException("ordering unavailable"));
        DepartureHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, ordering: ordering, logger: logger);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        (LogLevel Level, Exception? Exception, string Message) entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("bob", entry.Message);
    }

    [Fact]
    public async Task Should_LogError_When_UnconfirmedDepartureExceedsLateThreshold()
    {
        Departure overdueUnconfirmed = new()
        {
            AccountId = "carol",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddDays(-2)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 0) // PurgeFinishedAsync
            .EnqueueReader(DeparturesTable(overdueUnconfirmed)) // ConfirmInterruptedAsync
            .EnqueueReader(EmptyDeparturesTable()); // EraseDueAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        RecordingLogger<DepartureHousekeeping> logger = new();
        StubOrderingDirectory ordering = new(
            onHasUnfinished: (_, _) => throw new InvalidOperationException("ordering unavailable"));
        DepartureHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, ordering: ordering, logger: logger);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        (LogLevel Level, Exception? Exception, string Message) entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("carol", entry.Message);
    }

    [Fact]
    public async Task Should_LogError_When_DueErasureExceedsLateThreshold()
    {
        Departure overdueDue = new()
        {
            AccountId = "dave",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddDays(-3),
            ConfirmedAtUtc = BaseTime.AddDays(-3)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 0) // PurgeFinishedAsync
            .EnqueueReader(EmptyDeparturesTable()) // ConfirmInterruptedAsync
            .EnqueueReader(DeparturesTable(overdueDue)); // EraseDueAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        RecordingLogger<DepartureHousekeeping> logger = new();
        StubListingDirectory listings = new(onErase: (_, _) => throw new InvalidOperationException("sharing down"));
        DepartureHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, listings: listings, logger: logger);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        (LogLevel Level, Exception? Exception, string Message) entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("dave", entry.Message);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_KeepTimeCancelled()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueNonQuery(affectedRows: 0);
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        RecordingLogger<DepartureHousekeeping> logger = new();
        DepartureHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, logger: logger);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => housekeeping.KeepTimeAsync(cts.Token));

        Assert.Empty(logger.Entries);
    }

    private static Departures CreateDepartures(MembersDbContext db)
    {
        MemberVisibility visibility = new(new StubListingDirectory(), new StubProjectDirectory(), new StubCommerceDirectory());
        FakeTimeProvider clock = new(BaseTime);
        DepartureConfirmation confirmation = new(
            db, new StubMemberExchanges(), new StubOrderingDirectory(), visibility, clock);
        return new Departures(db, confirmation, visibility, clock);
    }

    private static DepartureHousekeeping CreateHousekeeping(
        MembersDbContext db,
        AlertsDbContext alertsDb,
        StubListingDirectory? listings = null,
        StubOrderingDirectory? ordering = null,
        StubApiEmailSender? emailSender = null,
        RecordingLogger<DepartureHousekeeping>? logger = null)
    {
        StubListingDirectory listingDirectory = listings ?? new StubListingDirectory();
        StubCommerceDirectory commerceDirectory = new();
        StubMemberExchanges exchanges = new();
        StubOrderingDirectory orderingDirectory = ordering ?? new StubOrderingDirectory();
        MemberVisibility visibility = new(listingDirectory, new StubProjectDirectory(), commerceDirectory);
        FakeTimeProvider clock = new(BaseTime);
        DepartureConfirmation confirmation = new(db, exchanges, orderingDirectory, visibility, clock);
        DepartureWarningSender warnings = new(
            db,
            new StubAccountDetails(),
            emailSender ?? new StubApiEmailSender(isConfigured: false),
            Options.Create(new ApiEmailOptions { WebsiteUrl = "https://coop-market.example" }),
            clock,
            new RecordingLogger<DepartureWarningSender>());
        MemberEraser eraser = new(
            db,
            listingDirectory,
            new StubProjectDirectory(),
            exchanges,
            orderingDirectory,
            new StubCatalogueDirectory(),
            commerceDirectory,
            CreateAlertInbox(alertsDb),
            new StubSignInAccounts(),
            clock);
        return new DepartureHousekeeping(
            db,
            confirmation,
            warnings,
            eraser,
            clock,
            logger ?? new RecordingLogger<DepartureHousekeeping>());
    }
}
