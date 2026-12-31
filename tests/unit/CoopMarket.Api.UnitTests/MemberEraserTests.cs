using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.Extensions.Time.Testing;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberEraserTests
{
    private static readonly Guid MemberId = Guid.Parse("99999999-9999-9999-9999-999999999999");

    [Fact]
    public async Task Should_EraseAllModulesBeforeDeletingSignInAccount_When_EraseCalled()
    {
        List<string> callLog = [];
        ScriptedDbCommandInterceptor membersCommands = new();
        // 6 profile mutations + 1 final Departures FinishedAtUtc update = 7 non-query SQL commands.
        for (int i = 0; i < 7; i++)
        {
            int step = i;
            membersCommands.EnqueueNonQuery((_, _) =>
            {
                callLog.Add($"members-sql:{step}");
                return 1;
            });
        }
        ScriptedDbCommandInterceptor alertsCommands = new();
        // AlertInbox.EraseAsync runs ExecuteDeleteAsync on Alerts and EmailQueue.
        alertsCommands.EnqueueNonQuery((_, _) => { callLog.Add("alerts:erase:0"); return 1; });
        alertsCommands.EnqueueNonQuery((_, _) => { callLog.Add("alerts:erase:1"); return 1; });

        await using MembersDbContext membersDb = CreateMembersDb(new SuppressingConnectionInterceptor(), membersCommands);
        await using AlertsDbContext alertsDb = CreateAlertsDb(new SuppressingConnectionInterceptor(), alertsCommands);
        StubSignInAccounts accounts = new(callLog);
        MemberEraser eraser = new(
            membersDb,
            new StubListingDirectory(callLog),
            new StubProjectDirectory(callLog),
            new StubMemberExchanges(callLog),
            new StubOrderingDirectory(callLog),
            new StubCatalogueDirectory(callLog),
            new StubCommerceDirectory(callLog),
            CreateAlertInbox(alertsDb),
            accounts,
            new FakeTimeProvider(BaseTime));

        Departure departure = new()
        {
            AccountId = "alice",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddMinutes(-5),
            ConfirmedAtUtc = BaseTime.AddMinutes(-5)
        };

        await eraser.EraseAsync(departure, CancellationToken.None);

        int accountDeleteIndex = callLog.IndexOf("accounts:delete:alice");
        Assert.True(accountDeleteIndex > 0, "Expected accounts.DeleteAsync to be called.");
        Assert.True(callLog.IndexOf("listings:erase") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("projects:erase") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("exchanges:erase") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("ordering:erase") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("catalogue:erase") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("commerce:erase") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("alerts:erase:0") < accountDeleteIndex);
        Assert.True(callLog.IndexOf("members-sql:5") < accountDeleteIndex);
        Assert.Equal(accountDeleteIndex + 1, callLog.IndexOf("members-sql:6"));
        Assert.Equal(["alice"], accounts.DeletedAccounts);
    }

    [Fact]
    public async Task Should_PropagateFailureWithoutDeletingAccount_When_ModuleEraserThrows()
    {
        List<string> callLog = [];
        await using MembersDbContext membersDb = CreateMembersDb(new RecordingDatabaseInterceptor());
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        StubSignInAccounts accounts = new(callLog);
        MemberEraser eraser = new(
            membersDb,
            new StubListingDirectory(callLog),
            new StubProjectDirectory(callLog),
            new StubMemberExchanges(callLog),
            new StubOrderingDirectory(callLog, onErase: (_, _) => throw new InvalidOperationException("ordering erase failed")),
            new StubCatalogueDirectory(callLog),
            new StubCommerceDirectory(callLog),
            CreateAlertInbox(alertsDb),
            accounts,
            new FakeTimeProvider(BaseTime));

        Departure departure = new()
        {
            AccountId = "bob",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddMinutes(-5),
            ConfirmedAtUtc = BaseTime.AddMinutes(-5)
        };

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            eraser.EraseAsync(departure, CancellationToken.None));

        Assert.Equal("ordering erase failed", error.Message);
        Assert.Equal(["listings:erase", "projects:erase", "exchanges:erase", "ordering:erase"], callLog);
        Assert.Empty(accounts.DeletedAccounts);
    }

    [Fact]
    public async Task Should_PropagateCancellationWithoutDeletingAccount_When_Cancelled()
    {
        List<string> callLog = [];
        await using MembersDbContext membersDb = CreateMembersDb(new RecordingDatabaseInterceptor());
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        StubSignInAccounts accounts = new(callLog);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        MemberEraser eraser = new(
            membersDb,
            new StubListingDirectory(callLog, onErase: (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }),
            new StubProjectDirectory(callLog),
            new StubMemberExchanges(callLog),
            new StubOrderingDirectory(callLog),
            new StubCatalogueDirectory(callLog),
            new StubCommerceDirectory(callLog),
            CreateAlertInbox(alertsDb),
            accounts,
            new FakeTimeProvider(BaseTime));

        Departure departure = new()
        {
            AccountId = "carol",
            MemberId = MemberId,
            StartedAtUtc = BaseTime.AddMinutes(-5),
            ConfirmedAtUtc = BaseTime.AddMinutes(-5)
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => eraser.EraseAsync(departure, cts.Token));

        Assert.Empty(accounts.DeletedAccounts);
    }
}
