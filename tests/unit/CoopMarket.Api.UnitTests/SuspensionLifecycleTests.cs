using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class SuspensionLifecycleTests
{
    private static readonly Guid MemberId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid SuspensionId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    [Fact]
    public async Task Should_HideMemberAndSettleEscalations_When_ApplyingActiveSuspension()
    {
        Suspension active = new()
        {
            Id = SuspensionId,
            MemberId = MemberId,
            Reason = "Repeated harassment",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddSeconds(-10)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(SuspensionsTable(active)) // ApplyAsync: MustApply query
            .EnqueueNonQuery(affectedRows: 0) // KeepTimeAsync: delete old suspensions
            .EnqueueReader(EmptyOutgoingAlertsTable()); // AlertSender.DeliverAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        List<string> callLog = [];
        StubListingDirectory listings = new(callLog);
        StubProjectDirectory projects = new(callLog);
        StubCommerceDirectory commerce = new(callLog);
        StubMemberExchanges exchanges = new(callLog);
        StubEscalations escalations = new(callLog);
        SuspensionHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, listings, projects, commerce, exchanges, escalations);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        Assert.Equal(["listings:hidden:True", "projects:hidden:True", "commerce:hidden:True", "exchanges:suspend", "escalations:settle"], callLog);
        Assert.Equal([(MemberId, SuspensionId)], exchanges.SuspendCalls);
        Assert.Equal([(MemberId, "admin-1")], escalations.SettledCalls);
    }

    [Fact]
    public async Task Should_RestoreVisibility_When_EndedSuspensionHasNoOtherRunningSuspension()
    {
        Suspension ended = new()
        {
            Id = SuspensionId,
            MemberId = MemberId,
            Reason = "Mistake",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddDays(-2)
        };
        ended.End("admin-2", BaseTime.AddSeconds(-20));
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(SuspensionsTable(ended)) // ApplyAsync: MustApply query
            .EnqueueReader(ScalarBoolTable(false)) // Running().AnyAsync: no other running suspension
            .EnqueueNonQuery(affectedRows: 0) // KeepTimeAsync: delete old suspensions
            .EnqueueReader(EmptyOutgoingAlertsTable()); // AlertSender.DeliverAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        List<string> callLog = [];
        StubListingDirectory listings = new(callLog);
        StubProjectDirectory projects = new(callLog);
        StubCommerceDirectory commerce = new(callLog);
        SuspensionHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, listings, projects, commerce);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        Assert.Equal(["listings:hidden:False", "projects:hidden:False", "commerce:hidden:False"], callLog);
    }

    [Fact]
    public async Task Should_ClearMustApplyFlag_When_SettleWindowElapsed()
    {
        Suspension settled = new()
        {
            Id = SuspensionId,
            MemberId = MemberId,
            Reason = "Policy violation",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddMinutes(-2)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(SuspensionsTable(settled)) // ApplyAsync: MustApply query
            .EnqueueNonQuery(affectedRows: 1) // ApplyAsync: ExecuteUpdateAsync(MustApply = false)
            .EnqueueNonQuery(affectedRows: 0) // KeepTimeAsync: delete old suspensions
            .EnqueueReader(EmptyOutgoingAlertsTable()); // AlertSender.DeliverAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        SuspensionHousekeeping housekeeping = CreateHousekeeping(db, alertsDb);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        Assert.Contains(commands.NonQueryCommands, sql => sql.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) && sql.Contains("MustApply", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Should_KeepMustApplyFlag_When_WithinSettleWindow()
    {
        Suspension recent = new()
        {
            Id = SuspensionId,
            MemberId = MemberId,
            Reason = "Policy violation",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddSeconds(-30)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(SuspensionsTable(recent)) // ApplyAsync: MustApply query
            .EnqueueNonQuery(affectedRows: 0) // KeepTimeAsync: delete old suspensions
            .EnqueueReader(EmptyOutgoingAlertsTable()); // AlertSender.DeliverAsync
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        SuspensionHousekeeping housekeeping = CreateHousekeeping(db, alertsDb);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        Assert.DoesNotContain(commands.NonQueryCommands, sql => sql.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) && sql.Contains("MustApply", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Should_LogErrorAndContinue_When_EffectApplicationThrows()
    {
        Guid secondId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        Guid secondMemberId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        Suspension failing = new()
        {
            Id = SuspensionId,
            MemberId = MemberId,
            Reason = "First",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddSeconds(-10)
        };
        Suspension succeeding = new()
        {
            Id = secondId,
            MemberId = secondMemberId,
            Reason = "Second",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddSeconds(-10)
        };
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(SuspensionsTable(failing, succeeding))
            .EnqueueNonQuery(affectedRows: 0)
            .EnqueueReader(EmptyOutgoingAlertsTable());
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        StubMemberExchanges exchanges = new(onSuspend: (memberId, _, _) =>
            memberId == MemberId ? throw new InvalidOperationException("exchanges failed") : Task.CompletedTask);
        StubEscalations escalations = new();
        RecordingLogger<SuspensionEffectApplier> logger = new();
        SuspensionHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, exchanges: exchanges, escalations: escalations, logger: logger);

        await housekeeping.KeepTimeAsync(CancellationToken.None);

        (LogLevel Level, Exception? Exception, string Message) entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains(SuspensionId.ToString(), entry.Message);
        Assert.Equal([(secondMemberId, "admin-1")], escalations.SettledCalls);
    }

    [Fact]
    public async Task Should_PropagateCancellationWithoutLogging_When_ApplyCancelled()
    {
        Suspension active = new()
        {
            Id = SuspensionId,
            MemberId = MemberId,
            Reason = "Cancelled",
            StartedBy = "admin-1",
            StartedAtUtc = BaseTime.AddSeconds(-10)
        };
        using CancellationTokenSource cts = new();
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(SuspensionsTable(active));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        StubListingDirectory listings = new(onSetHidden: (_, _, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });
        RecordingLogger<SuspensionEffectApplier> logger = new();
        SuspensionHousekeeping housekeeping = CreateHousekeeping(db, alertsDb, listings: listings, logger: logger);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => housekeeping.KeepTimeAsync(cts.Token));

        Assert.Empty(logger.Entries);
    }

    private static SuspensionHousekeeping CreateHousekeeping(
        MembersDbContext db,
        AlertsDbContext alertsDb,
        StubListingDirectory? listings = null,
        StubProjectDirectory? projects = null,
        StubCommerceDirectory? commerce = null,
        StubMemberExchanges? exchanges = null,
        StubEscalations? escalations = null,
        RecordingLogger<SuspensionEffectApplier>? logger = null)
    {
        FakeTimeProvider clock = new(BaseTime);
        MemberVisibility visibility = new(
            listings ?? new StubListingDirectory(),
            projects ?? new StubProjectDirectory(),
            commerce ?? new StubCommerceDirectory());
        SuspensionEffectApplier effects = new(
            db,
            visibility,
            exchanges ?? new StubMemberExchanges(),
            escalations ?? new StubEscalations(),
            clock,
            logger ?? new RecordingLogger<SuspensionEffectApplier>());
        AlertSender<MembersDbContext> alerts = new(
            db, CreateAlertInbox(alertsDb), new RecordingLogger<AlertSender<MembersDbContext>>());
        return new SuspensionHousekeeping(
            db,
            effects,
            alerts,
            Options.Create(new SuspensionOptions { ContactEmail = "help@coopmarket.test", HistoryYears = 6 }),
            clock);
    }
}
