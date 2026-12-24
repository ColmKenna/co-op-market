using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Moderation.Data;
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
        IConversationDirectory conversations, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        string details = form.Details?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (form.SubjectType is not { } type || !Enum.IsDefined(type))
            errors["subjectType"] = ["Choose what to report."];
        if (form.Reason is not { } reason || !Enum.IsDefined(reason))
            errors["reason"] = ["Choose what is wrong."];
        if (details.Length is 0 or > Report.DetailsMaxLength)
            errors["details"] = [$"Say what happened, in up to {Report.DetailsMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        ReportedSubject? subject = null;
        switch (form.SubjectType)
        {
            case ReportSubject.Listing when await listings.FindAsync(form.SubjectId, cancellationToken) is { } listing:
                subject = new ReportedSubject(ReportSubject.Listing, listing.Id, listing.MemberId, listing.Title, listing.Description);
                break;
            case ReportSubject.Member when await members.FindAsync(form.SubjectId, cancellationToken) is { } reported:
                subject = new ReportedSubject(ReportSubject.Member, reported.Id, reported.Id, "");
                break;
            case ReportSubject.Conversation when await conversations.FindAsync(form.SubjectId, cancellationToken) is { } conversation:
                if (!conversation.IsParty(member.Id))
                    return Results.Forbid();
                subject = new ReportedSubject(
                    ReportSubject.Conversation, conversation.Id, conversation.OtherMember(member.Id), conversation.ListingTitle);
                break;
        }

        if (subject is null)
            return Results.NotFound();
        // Nobody can report themselves.
        if (subject.MemberId == member.Id)
            return Results.Conflict();

        return await cases.ReportAsync(id, member.Id, subject, form.Reason!.Value, details, cancellationToken) is { } caseId
            ? Results.Ok(new ReportReceivedResponse(caseId))
            : Results.Conflict();
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Cases cases, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await cases.FindAsync(id, cancellationToken) is not { } moderated)
            return Results.NotFound();
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        Report[] own = [.. moderated.Reports.Where(report => report.ReporterId == member.Id)];
        bool isAboutYou = moderated.MemberId == member.Id;
        // Someone who was reported learns of it only when a moderator acts, and never who did it.
        if (isAboutYou ? !moderated.IsKnownToMember : own.Length == 0)
            return Results.Forbid();

        return Results.Ok(new OwnCaseResponse(
            moderated.SubjectType, moderated.Title,
            isAboutYou ? null : (await members.FindAsync(moderated.MemberId, cancellationToken))?.DisplayName,
            isAboutYou,
            [.. own.Select(report => new OwnReportResponse(report.Reason, report.Details, report.ReportedAtUtc))],
            // A reporter learns whether something was done, but not what happened to another member.
            moderated.Outcome switch
            {
                null => ReportProgress.Waiting,
                CaseOutcome.Dismissed => ReportProgress.Dismissed,
                CaseOutcome.ListingRemoved => ReportProgress.ListingRemoved,
                _ => isAboutYou ? ReportProgress.Warned : ReportProgress.Upheld
            },
            isAboutYou ? moderated.Note : null, moderated.ClosedAtUtc));
    }
}

/// <param name="SubjectType">What to report.</param>
/// <param name="SubjectId">The listing, the member's profile, or the request that led to the conversation.</param>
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
    Warned
}

internal sealed record OwnReportResponse(ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="SubjectType">What was reported.</param>
/// <param name="Title">The listing's title, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when that is whoever asks or they left.</param>
/// <param name="IsAboutYou">Whether it is about whoever asks. Otherwise they reported it.</param>
/// <param name="Reports">What whoever asks reported.</param>
/// <param name="Progress">How it stands.</param>
/// <param name="Note">What the moderator wrote to the member it is about, or null.</param>
/// <param name="ClosedAtUtc">When it was decided, or null.</param>
internal sealed record OwnCaseResponse(
    ReportSubject SubjectType, string Title, string? MemberName, bool IsAboutYou, IReadOnlyList<OwnReportResponse> Reports,
    ReportProgress Progress, string? Note, DateTimeOffset? ClosedAtUtc);
