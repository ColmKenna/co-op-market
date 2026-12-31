using System.Reflection;
using System.Security.Claims;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static CoopMarket.Api.UnitTests.MembersLifecycleTestSupport;

namespace CoopMarket.Api.UnitTests;

public sealed class SuspensionEndpointsTests
{
    private static readonly Guid AdminMemberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TargetMemberId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SuspensionId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid CaseId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly MethodInfo StartMethod =
        typeof(SuspensionEndpoints).GetMethod("StartAsync", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SuspensionEndpoints.StartAsync not found.");

    private static readonly MethodInfo GetRunningMethod =
        typeof(SuspensionEndpoints).GetMethod("GetRunningAsync", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SuspensionEndpoints.GetRunningAsync not found.");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\r\n  ")]
    public async Task Should_ReturnValidationProblem_When_ReasonBlankOrTooLong(string? blankReason)
    {
        SuspendRequest form = new(TargetMemberId, blankReason, null, null);

        IResult result = await InvokeStartAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal([$"Give the reason, in up to {Suspension.TextMaxLength} characters."],
            Assert.Contains("reason", errors));
    }

    [Fact]
    public async Task Should_ReturnValidationProblem_When_ReasonExceedsMaxLength()
    {
        SuspendRequest form = new(TargetMemberId, new string('r', Suspension.TextMaxLength + 1), null, null);

        IResult result = await InvokeStartAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal([$"Give the reason, in up to {Suspension.TextMaxLength} characters."],
            Assert.Contains("reason", errors));
    }

    [Fact]
    public async Task Should_ReturnValidationProblem_When_PrivateNoteTooLong()
    {
        SuspendRequest form = new(TargetMemberId, "Valid reason", new string('n', Suspension.TextMaxLength + 1), null);

        IResult result = await InvokeStartAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal([$"Write up to {Suspension.TextMaxLength} characters."],
            Assert.Contains("privateNote", errors));
    }

    [Fact]
    public async Task Should_ReturnForbid_When_AdminAccountIdMissing()
    {
        SuspendRequest form = new(TargetMemberId, "Policy breach", null, null);
        ClaimsPrincipal anonymous = new(new ClaimsIdentity());

        IResult result = await InvokeStartAsync(form, user: anonymous);

        Assert.IsType<ForbidHttpResult>(result);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_TargetMemberMissing()
    {
        SuspendRequest form = new(TargetMemberId, "Policy breach", null, null);
        StubMemberDirectory members = new StubMemberDirectory()
            .Add("admin-account", new MemberSummary(AdminMemberId, "Admin", null));

        IResult result = await InvokeStartAsync(form, members: members);

        Assert.IsType<NotFound>(result);
    }

    [Fact]
    public async Task Should_ReturnForbid_When_AdminSuspendsSelf()
    {
        SuspendRequest form = new(AdminMemberId, "Self suspension attempt", null, null);
        StubMemberDirectory members = new StubMemberDirectory()
            .Add("admin-account", new MemberSummary(AdminMemberId, "Admin", null));

        IResult result = await InvokeStartAsync(form, members: members);

        Assert.IsType<ForbidHttpResult>(result);
    }

    [Fact]
    public async Task Should_ReturnConflict_When_EscalationNotWaiting()
    {
        SuspendRequest form = new(TargetMemberId, "Escalated breach", null, CaseId);
        StubMemberDirectory members = new StubMemberDirectory()
            .Add("admin-account", new MemberSummary(AdminMemberId, "Admin", null))
            .Add("target-account", new MemberSummary(TargetMemberId, "Target", null));
        StubEscalations escalations = new(isWaiting: false);

        IResult result = await InvokeStartAsync(form, members: members, escalations: escalations);

        Assert.IsType<Conflict>(result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Should_ReturnBadRequest_When_RunningSuspensionsPageOutOfRange(int invalidPage)
    {
        await using MembersDbContext db = CreateMembersDb(new RecordingDatabaseInterceptor());
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        Suspensions suspensions = CreateSuspensions(db, alertsDb);

        IResult result = await (Task<IResult>)GetRunningMethod.Invoke(
            null, [invalidPage, suspensions, CancellationToken.None])!;

        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
    }

    private static IDictionary<string, string[]> AssertValidationProblem(IResult result)
    {
        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        return Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails).Errors;
    }

    private static async Task<IResult> InvokeStartAsync(
        SuspendRequest form,
        ClaimsPrincipal? user = null,
        IMemberDirectory? members = null,
        IEscalations? escalations = null)
    {
        await using MembersDbContext db = CreateMembersDb(new RecordingDatabaseInterceptor());
        await using AlertsDbContext alertsDb = CreateAlertsDb(new RecordingDatabaseInterceptor());
        Suspensions suspensions = CreateSuspensions(db, alertsDb);
        ClaimsPrincipal caller = user ?? new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "admin-account")]));
        IMemberDirectory directory = members ?? new StubMemberDirectory();
        IEscalations caseEscalations = escalations ?? new StubEscalations();
        FakeTimeProvider clock = new(BaseTime);
        StartSuspensionServices services = new(caller, directory, suspensions, caseEscalations, clock);

        return await (Task<IResult>)StartMethod.Invoke(
            null,
            [SuspensionId, form, services, CancellationToken.None])!;
    }

    private static Suspensions CreateSuspensions(MembersDbContext db, AlertsDbContext alertsDb)
    {
        FakeTimeProvider clock = new(BaseTime);
        MemberVisibility visibility = new(new StubListingDirectory(), new StubProjectDirectory(), new StubCommerceDirectory());
        SuspensionEffectApplier effects = new(
            db, visibility, new StubMemberExchanges(), new StubEscalations(), clock,
            new RecordingLogger<SuspensionEffectApplier>());
        AlertSender<MembersDbContext> alerts = new(
            db, CreateAlertInbox(alertsDb), new RecordingLogger<AlertSender<MembersDbContext>>());
        return new Suspensions(db, effects, alerts, clock);
    }
}
