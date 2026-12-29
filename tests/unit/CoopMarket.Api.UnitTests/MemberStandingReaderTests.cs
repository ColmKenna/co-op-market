using System.Reflection;
using System.Security.Claims;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberStandingReaderTests
{
    private static readonly MethodInfo GetOwnMethod =
        typeof(SuspensionEndpoints).GetMethod("GetOwnAsync", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SuspensionEndpoints.GetOwnAsync not found.");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Should_ReturnEmptyStanding_When_AccountIdMissing(string? accountId)
    {
        RecordingDatabaseInterceptor dbInterceptor = new();
        await using MembersDbContext db = CreateMembersDb(dbInterceptor);
        ClaimsPrincipal user = accountId is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", accountId)]));

        IResult result = await InvokeGetOwnAsync(user, db, "help@coopmarket.test");

        Ok<OwnSuspensionResponse> ok = Assert.IsType<Ok<OwnSuspensionResponse>>(result);
        Assert.NotNull(ok.Value);
        Assert.Null(ok.Value.Current);
        Assert.Null(ok.Value.Paused);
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
        ClaimsPrincipal user = new(new ClaimsIdentity([new Claim("sub", "alice")]));

        IResult result = await InvokeGetOwnAsync(user, db, "appeals@coopmarket.test");

        Ok<OwnSuspensionResponse> ok = Assert.IsType<Ok<OwnSuspensionResponse>>(result);
        Assert.NotNull(ok.Value);
        Assert.Equal(new SuspensionNotice("Unpaid dispute", suspendedAt, "appeals@coopmarket.test"), ok.Value.Current);
        Assert.Equal(new PauseNotice(pausedAt, deleteAt), ok.Value.Paused);
        Assert.Single(commands.Commands);
    }

    [Fact]
    public async Task Should_ReturnNullNotices_When_NoStandingRowFound()
    {
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(StandingRowTable(includeRow: false));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        ClaimsPrincipal user = new(new ClaimsIdentity([new Claim("sub", "unknown-user")]));

        IResult result = await InvokeGetOwnAsync(user, db, "appeals@coopmarket.test");

        Ok<OwnSuspensionResponse> ok = Assert.IsType<Ok<OwnSuspensionResponse>>(result);
        Assert.NotNull(ok.Value);
        Assert.Null(ok.Value.Current);
        Assert.Null(ok.Value.Paused);
        Assert.Single(commands.Commands);
    }

    [Fact]
    public async Task Should_ReturnOnlySuspensionNotice_When_NotPaused()
    {
        DateTimeOffset suspendedAt = BaseTime.AddDays(-5);
        ScriptedDbCommandInterceptor commands = new ScriptedDbCommandInterceptor()
            .EnqueueReader(StandingRowTable("Repeated no-show", suspendedAt));
        await using MembersDbContext db = CreateMembersDb(new SuppressingConnectionInterceptor(), commands);
        ClaimsPrincipal user = new(new ClaimsIdentity([new Claim("sub", "bob")]));

        IResult result = await InvokeGetOwnAsync(user, db, "support@coopmarket.test");

        Ok<OwnSuspensionResponse> ok = Assert.IsType<Ok<OwnSuspensionResponse>>(result);
        Assert.NotNull(ok.Value);
        Assert.Equal(new SuspensionNotice("Repeated no-show", suspendedAt, "support@coopmarket.test"), ok.Value.Current);
        Assert.Null(ok.Value.Paused);
    }

    private static Task<IResult> InvokeGetOwnAsync(ClaimsPrincipal user, MembersDbContext db, string contactEmail)
    {
        IOptions<SuspensionOptions> options = Options.Create(new SuspensionOptions { ContactEmail = contactEmail });
        return (Task<IResult>)GetOwnMethod.Invoke(null, [user, db, options, CancellationToken.None])!;
    }
}
