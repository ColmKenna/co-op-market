using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.Extensions.Options;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberStandingReaderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Should_ReturnEmptyStanding_When_AccountIdMissing(string? accountId)
    {
        RecordingDatabaseInterceptor dbInterceptor = new();
        await using MembersDbContext db = CreateMembersDb(dbInterceptor);
        MemberStandingReader reader = CreateReader(db, "help@coopmarket.test");

        OwnSuspensionResponse response = await reader.FindOwnAsync(accountId, CancellationToken.None);

        Assert.Null(response.Current);
        Assert.Null(response.Paused);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_MapSuspensionAndPauseNotices_When_BothActive()
    {
        DateTimeOffset suspendedAt = BaseTime.AddDays(-3);
        DateTimeOffset pausedAt = BaseTime.AddDays(-1);
        DateTimeOffset deleteAt = pausedAt.AddDays(90);
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(StandingRowTable("Unpaid dispute", suspendedAt, pausedAt, deleteAt));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        MemberStandingReader reader = CreateReader(db, "appeals@coopmarket.test");

        OwnSuspensionResponse response = await reader.FindOwnAsync("alice", CancellationToken.None);

        Assert.Equal(new SuspensionNotice("Unpaid dispute", suspendedAt, "appeals@coopmarket.test"), response.Current);
        Assert.Equal(new PauseNotice(pausedAt, deleteAt), response.Paused);
        Assert.Single(commands.Commands);
    }

    [Fact]
    public async Task Should_ReturnNullNotices_When_NoStandingRowFound()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(StandingRowTable(includeRow: false));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        MemberStandingReader reader = CreateReader(db, "appeals@coopmarket.test");

        OwnSuspensionResponse response = await reader.FindOwnAsync("unknown-user", CancellationToken.None);

        Assert.Null(response.Current);
        Assert.Null(response.Paused);
        Assert.Single(commands.Commands);
    }

    [Fact]
    public async Task Should_ReturnOnlySuspensionNotice_When_NotPaused()
    {
        DateTimeOffset suspendedAt = BaseTime.AddDays(-5);
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(StandingRowTable("Repeated no-show", suspendedAt));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        MemberStandingReader reader = CreateReader(db, "support@coopmarket.test");

        OwnSuspensionResponse response = await reader.FindOwnAsync("bob", CancellationToken.None);

        Assert.Equal(new SuspensionNotice("Repeated no-show", suspendedAt, "support@coopmarket.test"), response.Current);
        Assert.Null(response.Paused);
    }

    private static MemberStandingReader CreateReader(MembersDbContext db, string contactEmail) =>
        new(db, Options.Create(new SuspensionOptions { ContactEmail = contactEmail }));
}
