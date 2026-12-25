using System.Reflection;
using System.Security.Claims;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CoopMarket.Api.UnitTests;

public sealed class ReportEndpointsTests
{
    private static readonly Guid ReporterId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherMemberId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ThirdMemberId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid SubjectId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public async Task Should_ReturnSubjectTypeValidationError_When_ReportSubjectIsUndefinedNumericValue(int rawSubjectType)
    {
        SendReportRequest form = new((ReportSubject)rawSubjectType, SubjectId, ReportReason.Unsafe, "It wobbles");

        IResult result = await InvokeSendAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Choose what to report."], Assert.Contains("subjectType", errors));
        Assert.DoesNotContain("reason", errors);
        Assert.DoesNotContain("details", errors);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(99)]
    public async Task Should_ReturnReasonValidationError_When_ReportReasonIsUndefinedNumericValue(int rawReason)
    {
        SendReportRequest form = new(ReportSubject.Listing, SubjectId, (ReportReason)rawReason, "It wobbles");

        IResult result = await InvokeSendAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Choose what is wrong."], Assert.Contains("reason", errors));
        Assert.DoesNotContain("subjectType", errors);
        Assert.DoesNotContain("details", errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\r\n  ")]
    public async Task Should_ReturnDetailsValidationError_When_DetailsAreBlank(string? details)
    {
        SendReportRequest form = new(ReportSubject.Listing, SubjectId, ReportReason.Unsafe, details);

        IResult result = await InvokeSendAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal([$"Say what happened, in up to {Report.DetailsMaxLength} characters."], Assert.Contains("details", errors));
        Assert.DoesNotContain("subjectType", errors);
        Assert.DoesNotContain("reason", errors);
    }

    [Fact]
    public async Task Should_ReturnDetailsValidationError_When_TrimmedDetailsExceedMaxLength()
    {
        SendReportRequest form = new(ReportSubject.Listing, SubjectId, ReportReason.Unsafe, new string('x', Report.DetailsMaxLength + 1));

        IResult result = await InvokeSendAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal([$"Say what happened, in up to {Report.DetailsMaxLength} characters."], Assert.Contains("details", errors));
    }

    [Fact]
    public async Task Should_ReturnAllValidationErrors_When_AllFieldsAreMissingOrInvalid()
    {
        SendReportRequest form = new(null, SubjectId, null, "   ");

        IResult result = await InvokeSendAsync(form);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(3, errors.Count);
        Assert.Equal(["Choose what to report."], Assert.Contains("subjectType", errors));
        Assert.Equal(["Choose what is wrong."], Assert.Contains("reason", errors));
        Assert.Equal([$"Say what happened, in up to {Report.DetailsMaxLength} characters."], Assert.Contains("details", errors));
    }

    [Fact]
    public async Task Should_PassValidationAndReachSubjectLookup_When_TrimmedDetailsAreAtMaxLength()
    {
        string paddedMaxDetails = $"  {new string('x', Report.DetailsMaxLength)}  ";
        SendReportRequest form = new(ReportSubject.Listing, SubjectId, ReportReason.Other, paddedMaxDetails);

        IResult result = await InvokeSendAsync(form);

        Assert.IsType<NotFound>(result);
    }

    [Fact]
    public async Task Should_ReturnForbid_When_CallerHasNoMemberProfile()
    {
        SendReportRequest form = new(ReportSubject.Listing, SubjectId, ReportReason.Unsafe, "It wobbles");

        IResult result = await InvokeSendAsync(form, members: new StubMemberDirectory(signedIn: null));

        Assert.IsType<ForbidHttpResult>(result);
    }

    [Fact]
    public async Task Should_ReturnForbid_When_ReportingConversationCallerIsNotPartyTo()
    {
        SendReportRequest form = new(ReportSubject.Conversation, SubjectId, ReportReason.Dishonest, "Bad message");
        StubConversationDirectory conversations = new(new ConversationParties(SubjectId, OtherMemberId, ThirdMemberId, "Ladder"));

        IResult result = await InvokeSendAsync(form, conversations: conversations);

        Assert.IsType<ForbidHttpResult>(result);
    }

    [Fact]
    public async Task Should_ReturnConflict_When_ReportingOwnListing()
    {
        SendReportRequest form = new(ReportSubject.Listing, SubjectId, ReportReason.Unsafe, "My own listing");
        StubListingDirectory listings = new(new ListingOffer(SubjectId, ReporterId, ListingKind.Item, "Ladder", "Six metres", true));

        IResult result = await InvokeSendAsync(form, listings: listings);

        Assert.IsType<Conflict>(result);
    }

    [Fact]
    public async Task Should_ReturnConflict_When_ReportingOwnMemberProfile()
    {
        SendReportRequest form = new(ReportSubject.Member, ReporterId, ReportReason.Other, "Myself");
        StubMemberDirectory members = new(
            signedIn: new MemberSummary(ReporterId, "Bobby", null),
            byId: new MemberSummary(ReporterId, "Bobby", null));

        IResult result = await InvokeSendAsync(form, members: members);

        Assert.IsType<Conflict>(result);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(CaseOutcome.Dismissed, false)]
    [InlineData(CaseOutcome.Escalated, false)]
    [InlineData(CaseOutcome.Warned, true)]
    [InlineData(CaseOutcome.ListingRemoved, true)]
    public void Should_ReportExpectedMemberVisibility_When_CaseHasOutcome(CaseOutcome? outcome, bool expectedIsKnownToMember)
    {
        ModerationCase moderated = new()
        {
            SubjectType = ReportSubject.Listing,
            SubjectId = SubjectId,
            MemberId = OtherMemberId,
            Title = "Ladder",
            OpenedAtUtc = DateTimeOffset.UnixEpoch
        };
        if (outcome is { } decided)
            moderated.Close(decided, "Note", "mod", DateTimeOffset.UnixEpoch);

        Assert.Equal(expectedIsKnownToMember, moderated.IsKnownToMember);
    }

    private static async Task<IResult> InvokeSendAsync(
        SendReportRequest form,
        StubMemberDirectory? members = null,
        StubListingDirectory? listings = null,
        StubConversationDirectory? conversations = null)
    {
        MethodInfo sendMethod = typeof(ReportEndpoints).GetMethod("SendAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        ClaimsPrincipal user = new(new ClaimsIdentity([new Claim("sub", "reporter-account")], "Test"));
        object?[] args =
        [
            Guid.NewGuid(),
            form,
            user,
            null!,
            members ?? new StubMemberDirectory(new MemberSummary(ReporterId, "Bobby", null)),
            listings ?? new StubListingDirectory(null),
            conversations ?? new StubConversationDirectory(null),
            CancellationToken.None
        ];
        return await (Task<IResult>)sendMethod.Invoke(null, args)!;
    }

    private static IDictionary<string, string[]> AssertValidationProblem(IResult result)
    {
        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        return details.Errors;
    }

    private sealed class StubMemberDirectory(MemberSummary? signedIn, MemberSummary? byId = null) : IMemberDirectory
    {
        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(byId?.Id == id ? byId : null);

        public Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult(signedIn);
    }

    private sealed class StubListingDirectory(ListingOffer? offer) : IListingDirectory
    {
        public Task<ListingOffer?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(offer?.Id == id ? offer : null);

        public Task<bool> ReserveAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task LendAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task CloseAsync(Guid id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task ReleaseAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task TakeDownAsync(Guid id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class StubConversationDirectory(ConversationParties? conversation) : IConversationDirectory
    {
        public Task<ConversationParties?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(conversation?.Id == id ? conversation : null);

        public Task<IReadOnlyList<ConversationMessage>> ReadAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
