using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>For moderators. Nobody can handle a case that they are part of.</summary>
internal static class ModerationEndpoints
{
    public static void MapModerationEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder cases = app.MapGroup("/api/v1/moderation/cases")
            .RequireAuthorization(CoopMarketAuthPolicies.ModeratorPolicy)
            .WithTags(ModerationModule.Name);

        cases.MapGet("/", GetQueueAsync);
        cases.MapGet("/{id:guid}", GetAsync);
        cases.MapPut("/{id:guid}/severity", RankAsync);
        cases.MapPost("/{id:guid}/conversation", OpenConversationAsync);
        cases.MapPost("/{id:guid}/closing", CloseAsync);
        cases.MapPost("/{id:guid}/review", DeclineAsync).RequireAuthorization(CoopMarketAuthPolicies.AdminApiScopePolicy);
        app.MapGet("/api/v1/moderation/escalations", GetEscalatedAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.AdminApiScopePolicy)
            .WithTags(ModerationModule.Name);
    }

    private static async Task<IResult> GetQueueAsync(
        bool? closed, int? page, ClaimsPrincipal user, Cases cases, IMemberDirectory members, CancellationToken cancellationToken) =>
        await AnswerPageAsync(
            page, user, members, (own, wanted) => cases.FindAsync(closed == true, own, wanted, cancellationToken), cancellationToken);

    /// <summary>What moderators passed on, for administrators to decide.</summary>
    private static async Task<IResult> GetEscalatedAsync(
        int? page, ClaimsPrincipal user, Cases cases, IMemberDirectory members, CancellationToken cancellationToken) =>
        await AnswerPageAsync(
            page, user, members, (own, wanted) => cases.FindEscalatedAsync(own, wanted, cancellationToken), cancellationToken);

    private static async Task<IResult> AnswerPageAsync(
        int? page, ClaimsPrincipal user, IMemberDirectory members,
        Func<Guid?, int, Task<(IReadOnlyList<ModerationCase> Cases, bool HasMore)>> find, CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        (IReadOnlyList<ModerationCase> found, bool hasMore) = await find((await members.FindAsync(user, cancellationToken))?.Id, page ?? 1);
        Dictionary<Guid, string> names = await FindNamesAsync(found, members, cancellationToken);
        return Results.Ok(new QueueResponse([.. found.Select(moderated => CaseSummaryResponse.From(moderated, names))], hasMore));
    }

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Cases cases, IMemberDirectory members, CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, cases, members,
            async (moderated, _) =>
            {
                Task<Dictionary<Guid, string>> namesTask = FindNamesAsync([moderated], members, cancellationToken);
                Task<int> earlierCasesTask = cases.CountEarlierAsync(moderated.MemberId, cancellationToken);
                await Task.WhenAll(namesTask, earlierCasesTask);
                return Results.Ok(new CaseResponse(
                    CaseSummaryResponse.From(moderated, await namesTask),
                    moderated.Description, moderated.Note, moderated.Review, moderated.ReviewNote,
                    await earlierCasesTask,
                    [.. moderated.Events.Select(step => new CaseEventResponse(step.Kind, step.Detail, step.AccountId, step.AtUtc))]));
            },
            cancellationToken);

    private static Task<IResult> RankAsync(
        Guid id, SeverityRequest form, ClaimsPrincipal user, Cases cases, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, cases, members,
            async (_, accountId) => form.Severity is not { } severity || !Enum.IsDefined(severity)
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["severity"] = ["Choose how severe it is."] })
                : ApiResults.NoContentOrConflict(await cases.RankAsync(id, severity, accountId, cancellationToken)),
            cancellationToken);

    /// <summary>Shows a reported conversation. Each call is recorded for good, before anything is read.</summary>
    private static Task<IResult> OpenConversationAsync(
        Guid id, ClaimsPrincipal user, Cases cases, IMemberDirectory members, IConversationDirectory conversations,
        CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, cases, members,
            async (moderated, accountId) =>
            {
                if (moderated.SubjectType != ReportSubject.Conversation)
                    return Results.NotFound();
                if (!await cases.OpenConversationAsync(id, accountId, cancellationToken))
                    return Results.Conflict();

                IReadOnlyList<ConversationMessage> messages = await conversations.ReadAsync(moderated.SubjectId, cancellationToken);
                Dictionary<Guid, string> names = await members.FindNamesAsync(
                    [.. messages.Select(message => message.AuthorId).Distinct()], cancellationToken);
                return Results.Ok(messages.Select(message => ReadMessageResponse.From(message, names)));
            },
            cancellationToken);

    private static Task<IResult> CloseAsync(
        Guid id, CloseCaseRequest form, ClaimsPrincipal user, Cases cases, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, cases, members,
            async (moderated, accountId) =>
            {
                string? note = string.IsNullOrWhiteSpace(form.Note) ? null : form.Note.Trim();
                var errors = new Dictionary<string, string[]>();
                if (form.Outcome is not { } outcome || !Enum.IsDefined(outcome) ||
                    (outcome == CaseOutcome.ListingRemoved && moderated.SubjectType != ReportSubject.Listing) ||
                    (outcome == CaseOutcome.RatingRemoved && moderated.SubjectType != ReportSubject.Rating))
                    errors["outcome"] = ["Choose what to do."];
                if (note?.Length > ModerationCase.NoteMaxLength)
                    errors["note"] = [$"Write up to {ModerationCase.NoteMaxLength} characters."];
                else if (note is null && form.Outcome != CaseOutcome.Dismissed)
                    errors["note"] = ["Give the reason."];
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);

                return ApiResults.NoContentOrConflict(await cases.CloseAsync(id, form.Outcome!.Value, note, form.ReportCount, accountId, cancellationToken));
            },
            cancellationToken);

    /// <summary>Settles an escalated case without a suspension. Suspending the member settles it otherwise.</summary>
    private static Task<IResult> DeclineAsync(
        Guid id, ReviewRequest form, ClaimsPrincipal user, Cases cases, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, cases, members,
            async (_, accountId) => form.Note?.Trim() is { Length: > 0 and <= ModerationCase.NoteMaxLength } note
                ? ApiResults.NoContentOrConflict(await cases.DeclineAsync(id, note, accountId, cancellationToken))
                : Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["note"] = [$"Give the reason, in up to {ModerationCase.NoteMaxLength} characters."]
                }),
            cancellationToken);

    private static async Task<IResult> AsModeratorAsync(
        Guid id, ClaimsPrincipal user, Cases cases, IMemberDirectory members,
        Func<ModerationCase, string, Task<IResult>> action, CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? accountId))
            return Results.Forbid();

        Task<ModerationCase?> caseTask = cases.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(caseTask, memberTask);

        if (await caseTask is not { } moderated)
            return Results.NotFound();
        if (await memberTask is { } member &&
            (moderated.MemberId == member.Id || moderated.Reports.Any(report => report.ReporterId == member.Id)))
            return Results.Forbid();

        return await action(moderated, accountId);
    }

    private static Task<Dictionary<Guid, string>> FindNamesAsync(
        IEnumerable<ModerationCase> cases, IMemberDirectory members, CancellationToken cancellationToken) =>
        members.FindNamesAsync(
            [.. cases.SelectMany(moderated => moderated.Reports.Select(report => report.ReporterId).Append(moderated.MemberId)).Distinct()],
            cancellationToken);
}

/// <param name="Note">Why the member isn't suspended. Only the staff read it.</param>
internal sealed record ReviewRequest(string? Note);

internal sealed record SeverityRequest(Severity? Severity);

/// <param name="Outcome">What to do.</param>
/// <param name="Note">Why. The member reads it when they are warned, or lose a listing or a rating. Needed unless the case is dismissed.</param>
/// <param name="ReportCount">How many reports the moderator saw, so that a later one isn't decided unread.</param>
internal sealed record CloseCaseRequest(CaseOutcome? Outcome, string? Note, int ReportCount);

/// <param name="ReporterName">Who reported it, or null when they left.</param>
internal sealed record CaseReportResponse(string? ReporterName, ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="SubjectId">The listing, the member's profile, or the request that led to the conversation.</param>
/// <param name="Title">The listing's title at the time, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when they left.</param>
/// <param name="Outcome">Null while it is open.</param>
/// <param name="Reports">Oldest first.</param>
internal sealed record CaseSummaryResponse(
    Guid Id, ReportSubject SubjectType, Guid SubjectId, string Title, Guid MemberId, string? MemberName, Severity Severity,
    DateTimeOffset OpenedAtUtc, CaseOutcome? Outcome, DateTimeOffset? ClosedAtUtc, IReadOnlyList<CaseReportResponse> Reports)
{
    public static CaseSummaryResponse From(ModerationCase moderated, Dictionary<Guid, string> names) => new(
        moderated.Id, moderated.SubjectType, moderated.SubjectId, moderated.Title, moderated.MemberId,
        names.GetValueOrDefault(moderated.MemberId), moderated.Severity, moderated.OpenedAtUtc, moderated.Outcome, moderated.ClosedAtUtc,
        [
            .. moderated.Reports.Select(report => new CaseReportResponse(
                names.GetValueOrDefault(report.ReporterId), report.Reason, report.Details, report.ReportedAtUtc))
        ]);
}

internal sealed record QueueResponse(IReadOnlyList<CaseSummaryResponse> Cases, bool HasMore);

/// <param name="AccountId">The moderator's account.</param>
internal sealed record CaseEventResponse(CaseEventKind Kind, string? Detail, string AccountId, DateTimeOffset AtUtc);

/// <param name="Description">The listing's description at the first report, or null.</param>
/// <param name="Note">What the moderator wrote with the decision, or null.</param>
/// <param name="Review">What an administrator decided once it was escalated, or null.</param>
/// <param name="ReviewNote">Why they didn't suspend the member, or null.</param>
/// <param name="EarlierCases">How often a moderator already acted on reports about this member.</param>
/// <param name="Events">What moderators did, oldest first.</param>
internal sealed record CaseResponse(
    CaseSummaryResponse Case, string? Description, string? Note, ReviewOutcome? Review, string? ReviewNote, int EarlierCases, IReadOnlyList<CaseEventResponse> Events);

/// <param name="AuthorName">Who wrote it, or null when they left.</param>
/// <param name="IsDeleted">Whether the text is gone, because its author left.</param>
/// <param name="AmountCents">The money in the terms it proposes, in euro cents, or null.</param>
internal sealed record ReadMessageResponse(
    string? AuthorName, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted, int? AmountCents)
{
    public static ReadMessageResponse From(ConversationMessage message, Dictionary<Guid, string> names) => new(
        names.GetValueOrDefault(message.AuthorId), message.Text, message.InReturn, message.ReturnBy, message.SentAtUtc, message.IsDeleted,
        message.AmountCents);
}
