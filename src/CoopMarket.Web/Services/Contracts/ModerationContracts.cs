using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>Why the member can't take part at the moment.</summary>
/// <param name="ContactEmail">Where they can object.</param>
public sealed record SuspensionNoticeDto(string Reason, DateTimeOffset StartedAtUtc, string ContactEmail);

public sealed record PauseNoticeDto(DateTimeOffset StartedAtUtc, DateTimeOffset DeleteAtUtc);

/// <param name="Current">Null when the member isn't suspended.</param>
/// <param name="Paused">Non-null when the member paused their account for 90 days.</param>
public sealed record OwnSuspensionDto(SuspensionNoticeDto? Current, PauseNoticeDto? Paused = null);

public sealed record RunningSuspensionDto(Guid MemberId, string MemberName, DateTimeOffset StartedAtUtc);

public sealed record RunningSuspensionsDto(IReadOnlyList<RunningSuspensionDto> Running, bool HasMore);

/// <param name="Reason">What the member reads.</param>
/// <param name="PrivateNote">What only administrators read, or null.</param>
/// <param name="CaseId">The report that led to it, or null.</param>
/// <param name="StartedBy">The administrator's account.</param>
/// <param name="EndedBy">Who reinstated the member, or null when it still runs or they left.</param>
/// <param name="EndedAtUtc">Null while it runs.</param>
public sealed record SuspensionDto(
    Guid Id, string Reason, string? PrivateNote, Guid? CaseId, string StartedBy, DateTimeOffset StartedAtUtc,
    string? EndedBy, DateTimeOffset? EndedAtUtc);

/// <param name="MemberName">Whose record it is, or null when they left.</param>
/// <param name="IsYou">Whether it is the administrator's own record, which they can't change.</param>
/// <param name="Suspensions">Latest first.</param>
public sealed record SuspensionHistoryDto(string? MemberName, bool IsYou, IReadOnlyList<SuspensionDto> Suspensions)
{
    public SuspensionDto? Running => Suspensions.FirstOrDefault(suspension => suspension.EndedAtUtc is null);
}

/// <summary>What a report is about.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportSubject>))]
public enum ReportSubject
{
    Listing,
    Member,
    Conversation,
    Rating
}

/// <summary>Why a member reports something.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportReason>))]
public enum ReportReason
{
    Unsafe,
    Dishonest,
    Inappropriate,
    Other
}

/// <summary>What a member may know about something they reported, or that was reported about them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportProgress>))]
public enum ReportProgress
{
    Waiting,
    Dismissed,
    Upheld,
    ListingRemoved,
    Warned,
    RatingRemoved
}

public sealed record ReportReceivedDto(Guid CaseId);

public sealed record OwnReportDto(ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="Title">The listing's title, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when that is the member who asks, when they left, and for a rating.</param>
/// <param name="IsAboutYou">Whether it is about the member who asks. Otherwise they reported it.</param>
/// <param name="Note">What a moderator wrote to the member it is about, or null.</param>
public sealed record OwnCaseDto(
    ReportSubject SubjectType, string Title, string? MemberName, bool IsAboutYou, IReadOnlyList<OwnReportDto> Reports,
    ReportProgress Progress, string? Note, DateTimeOffset? ClosedAtUtc);

[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity
{
    Low,
    Normal,
    High,
    Urgent
}

/// <summary>What a moderator decided.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaseOutcome>))]
public enum CaseOutcome
{
    Dismissed,
    ListingRemoved,
    Warned,
    Escalated,
    RatingRemoved
}

/// <summary>What an administrator decided about a report that a moderator passed on.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReviewOutcome>))]
public enum ReviewOutcome
{
    NotSuspended,
    Suspended
}

/// <param name="ReporterName">Who reported it, or null when they left.</param>
public sealed record CaseReportDto(string? ReporterName, ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="Title">The listing's title at the time, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when they left.</param>
/// <param name="Outcome">Null while it is open.</param>
public sealed record CaseSummaryDto(
    Guid Id, ReportSubject SubjectType, Guid SubjectId, string Title, Guid MemberId, string? MemberName, Severity Severity,
    DateTimeOffset OpenedAtUtc, CaseOutcome? Outcome, DateTimeOffset? ClosedAtUtc, IReadOnlyList<CaseReportDto> Reports);

public sealed record QueueDto(IReadOnlyList<CaseSummaryDto> Cases, bool HasMore);

[JsonConverter(typeof(JsonStringEnumConverter<CaseEventKind>))]
public enum CaseEventKind
{
    Ranked,
    ConversationRead,
    Closed,
    Reviewed
}

public sealed record CaseEventDto(CaseEventKind Kind, string? Detail, string AccountId, DateTimeOffset AtUtc);

/// <param name="Description">The listing's description at the first report, or null.</param>
/// <param name="Review">What an administrator decided once a moderator passed it on, or null.</param>
/// <param name="ReviewNote">Why they didn't suspend the member, or null.</param>
/// <param name="EarlierCases">How often a moderator already acted on reports about this member.</param>
public sealed record CaseDto(
    CaseSummaryDto Case, string? Description, string? Note, int EarlierCases, IReadOnlyList<CaseEventDto> Events,
    ReviewOutcome? Review = null, string? ReviewNote = null);

/// <summary>A message in a conversation that a moderator opened.</summary>
/// <param name="AuthorName">Who wrote it, or null when they left.</param>
/// <param name="IsDeleted">Whether the text is gone, because its author left.</param>
/// <param name="AmountCents">The money in the terms it proposes, in euro cents, or null.</param>
public sealed record ReadMessageDto(
    string? AuthorName, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted = false,
    int? AmountCents = null);
