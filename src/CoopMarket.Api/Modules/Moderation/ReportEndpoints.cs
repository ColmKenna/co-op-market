using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Sharing;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>For the members who report something, and the ones a moderator acted on.</summary>
internal static class ReportEndpoints
{
    public static void MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder reports = app.MapGroup("/api/v1/reports")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ModerationModule.Name);

        reports.MapPut("/{id:guid}", SendAsync).AllowWhileSuspended();
        reports.MapGet("/cases/{id:guid}", GetAsync);
    }

    private static async Task<IResult> SendAsync(
        Guid id, SendReportRequest form, ClaimsPrincipal user, Cases cases, IMemberDirectory members, IListingDirectory listings,
        IConversationDirectory conversations, IRatings ratings, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        Dictionary<string, string[]> errors = ValidateReportRequest(form, out string details);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        (ReportedSubject? subject, IResult? error) = await ResolveSubjectAsync(
            form.SubjectType!.Value, form.SubjectId, member.Id, members, listings, conversations, ratings, cancellationToken);
        if (error is not null)
            return error;
        // Nobody can report themselves.
        if (subject!.MemberId == member.Id)
            return Results.Conflict();

        return await cases.ReportAsync(id, member.Id, subject, form.Reason!.Value, details, cancellationToken) is { } caseId
            ? Results.Ok(new ReportReceivedResponse(caseId))
            : Results.Conflict();
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Cases cases, IMemberDirectory members, CancellationToken cancellationToken)
    {
        Task<ModerationCase?> caseTask = cases.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(caseTask, memberTask);

        if (await caseTask is not { } moderated)
            return Results.NotFound();
        if (await memberTask is not { } member)
            return Results.Forbid();

        Report[] own = [.. moderated.Reports.Where(report => report.ReporterId == member.Id)];
        bool isAboutYou = moderated.MemberId == member.Id;
        // Someone who was reported learns of it only when a moderator acts, and never who did it.
        if (isAboutYou ? !moderated.IsKnownToMember : own.Length == 0)
            return Results.Forbid();

        return Results.Ok(new OwnCaseResponse(
            moderated.SubjectType, moderated.Title,
            // Ratings don't say who wrote them, and a report doesn't tell either.
            isAboutYou || moderated.SubjectType == ReportSubject.Rating
                ? null
                : (await members.FindAsync(moderated.MemberId, cancellationToken))?.DisplayName,
            isAboutYou,
            [.. own.Select(report => new OwnReportResponse(report.Reason, report.Details, report.ReportedAtUtc))],
            // A reporter learns whether something was done, but not what happened to another member.
            MapProgress(moderated.Outcome, isAboutYou),
            isAboutYou ? moderated.Note : null, moderated.ClosedAtUtc));
    }

    internal static Dictionary<string, string[]> ValidateReportRequest(SendReportRequest form, out string details)
    {
        details = form.Details?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (form.SubjectType is not { } type || !Enum.IsDefined(type))
            errors["subjectType"] = ["Choose what to report."];
        if (form.Reason is not { } reason || !Enum.IsDefined(reason))
            errors["reason"] = ["Choose what is wrong."];
        if (details.Length is 0 or > Report.DetailsMaxLength)
            errors["details"] = [$"Say what happened, in up to {Report.DetailsMaxLength} characters."];
        return errors;
    }

    internal static ReportProgress MapProgress(CaseOutcome? outcome, bool isAboutYou) =>
        outcome switch
        {
            null => ReportProgress.Waiting,
            CaseOutcome.Dismissed => ReportProgress.Dismissed,
            CaseOutcome.ListingRemoved => ReportProgress.ListingRemoved,
            CaseOutcome.RatingRemoved => ReportProgress.RatingRemoved,
            _ => isAboutYou ? ReportProgress.Warned : ReportProgress.Upheld
        };

    private static async Task<(ReportedSubject? Subject, IResult? Error)> ResolveSubjectAsync(
        ReportSubject subjectType, Guid subjectId, Guid reporterId, IMemberDirectory members, IListingDirectory listings,
        IConversationDirectory conversations, IRatings ratings, CancellationToken cancellationToken)
    {
        switch (subjectType)
        {
            case ReportSubject.Listing when await listings.FindAsync(subjectId, cancellationToken) is { } listing:
                return (new ReportedSubject(ReportSubject.Listing, listing.Id, listing.MemberId, listing.Title, listing.Description), null);
            case ReportSubject.Member when await members.FindAsync(subjectId, cancellationToken) is { } reported:
                return (new ReportedSubject(ReportSubject.Member, reported.Id, reported.Id, ""), null);
            case ReportSubject.Conversation when await conversations.FindAsync(subjectId, cancellationToken) is { } conversation:
                return conversation.IsParty(reporterId)
                    ? (new ReportedSubject(ReportSubject.Conversation, conversation.Id, conversation.OtherMember(reporterId), conversation.ListingTitle), null)
                    : (null, Results.Forbid());
            case ReportSubject.Rating when await ratings.FindAsync(subjectId, cancellationToken) is { } rating:
                return (new ReportedSubject(ReportSubject.Rating, rating.Id, rating.AuthorId, rating.Title, rating.Text), null);
            default:
                return (null, Results.NotFound());
        }
    }
}

/// <param name="SubjectType">What to report.</param>
/// <param name="SubjectId">The listing, the member's profile, the request that led to the conversation, or the rating.</param>
/// <param name="Reason">What is wrong.</param>
/// <param name="Details">What happened, in the member's words.</param>
internal sealed record SendReportRequest(ReportSubject? SubjectType, Guid SubjectId, ReportReason? Reason, string? Details);

/// <param name="CaseId">Where to follow it.</param>
internal sealed record ReportReceivedResponse(Guid CaseId);

/// <summary>What a member may know about a case.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ReportProgress>))]
internal enum ReportProgress
{
    Waiting,
    Dismissed,

    /// <summary>A moderator acted on it. Only for whoever reported it.</summary>
    Upheld,

    ListingRemoved,

    /// <summary>Only for the member who was warned.</summary>
    Warned,

    RatingRemoved
}

internal sealed record OwnReportResponse(ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="SubjectType">What was reported.</param>
/// <param name="Title">The listing's title, which rating it is, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when that is whoever asks, when they left, and for a rating.</param>
/// <param name="IsAboutYou">Whether it is about whoever asks. Otherwise they reported it.</param>
/// <param name="Reports">What whoever asks reported.</param>
/// <param name="Progress">How it stands.</param>
/// <param name="Note">What the moderator wrote to the member it is about, or null.</param>
/// <param name="ClosedAtUtc">When it was decided, or null.</param>
internal sealed record OwnCaseResponse(
    ReportSubject SubjectType, string Title, string? MemberName, bool IsAboutYou, IReadOnlyList<OwnReportResponse> Reports,
    ReportProgress Progress, string? Note, DateTimeOffset? ClosedAtUtc);
