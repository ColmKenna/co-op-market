using System.Net;
using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="IsSuspended">Whether an administrator suspended them. Only they and the staff still see the profile.</param>
/// <param name="CanSuspend">Whether the member who asks may suspend or reinstate them.</param>
public sealed record MemberDto(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc, string? Area, bool IsYou,
    int? DistanceKm = null, VerificationSummaryDto? Verification = null, bool IsVerificationPending = false,
    bool IsSuspended = false, bool CanSuspend = false, VouchesDto? Vouches = null, bool IsBlockedByYou = false);

/// <summary>Someone whom the member blocked.</summary>
public sealed record BlockDto(Guid MemberId, string MemberName, DateTimeOffset CreatedAtUtc);

/// <summary>What the viewer may do about vouching for someone.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VouchState>))]
public enum VouchState
{
    None,

    /// <summary>They have to get verified first.</summary>
    NeedsVerification,

    Possible,
    Given
}

public sealed record VouchDto(Guid AuthorId, string AuthorName, DateTimeOffset CreatedAtUtc);

/// <param name="Count">How many members vouch.</param>
/// <param name="Shown">The first of them. The viewer comes before the others.</param>
public sealed record VouchesDto(int Count, IReadOnlyList<VouchDto> Shown, VouchState Yours);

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

/// <summary>What an administrator checked about a member.</summary>
/// <param name="IdentityAtUtc">When their identity was approved, or null.</param>
/// <param name="AddressAtUtc">When their address was approved, or null.</param>
/// <param name="HasMoved">Whether they chose another town after the address was checked.</param>
public sealed record VerificationSummaryDto(DateTimeOffset? IdentityAtUtc, DateTimeOffset? AddressAtUtc, bool HasMoved);

[JsonConverter(typeof(JsonStringEnumConverter<VerificationKind>))]
public enum VerificationKind
{
    Identity,
    Address
}

/// <summary>How evidence that a member sent stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VerificationStatus>))]
public enum VerificationStatus
{
    Pending,
    Approved,
    Rejected,
    Withdrawn,
    Expired
}

/// <param name="Reason">Why it was rejected, or null.</param>
/// <param name="HasMoved">Whether the member chose another town since, for an address.</param>
public sealed record OwnSubmissionDto(
    Guid Id, VerificationKind Kind, VerificationStatus Status, DateTimeOffset SentAtUtc, string? Reason, bool HasMoved);

/// <param name="Summary">What other members see, or null when nothing was checked.</param>
/// <param name="Latest">What the member sent last, unless they took it back, or null.</param>
public sealed record OwnVerificationDto(VerificationSummaryDto? Summary, string? Area, OwnSubmissionDto? Latest);

/// <param name="IsNewAddress">Whether an address of theirs was approved before.</param>
/// <param name="IsLate">Whether it has waited too long.</param>
public sealed record WaitingVerificationDto(
    Guid Id, string MemberName, VerificationKind Kind, string? Place, bool IsNewAddress, DateTimeOffset SentAtUtc, bool IsLate);

public sealed record VerificationQueueDto(IReadOnlyList<WaitingVerificationDto> Waiting, bool HasMore);

/// <param name="FullName">The name on their account, or null once it is decided.</param>
/// <param name="Place">The town they had chosen when they sent it, or null.</param>
/// <param name="PictureIds">None once it is decided.</param>
public sealed record VerificationDto(
    Guid Id, Guid MemberId, string? MemberName, string? FullName, VerificationKind Kind, string? Place, bool HasMoved,
    bool IsNewAddress, DateTimeOffset SentAtUtc, VerificationStatus Status, DateTimeOffset? DecidedAtUtc, string? Reason,
    IReadOnlyList<Guid> PictureIds);

/// <summary>How a member was reviewed.</summary>
/// <param name="Average">Out of 5, to one decimal.</param>
public sealed record ReviewSummaryDto(int Count, double Average);

/// <param name="Rating">From 1 to 5.</param>
/// <param name="AuthorName">Who wrote it, or null when they left.</param>
public sealed record ReviewDto(
    int Rating, string Comment, string? AuthorName, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc);

/// <param name="Summary">Of every review, or null when there are none.</param>
/// <param name="Reviews">One page, newest first.</param>
/// <param name="Disputes">The claims that moderators decided against the member lately, or null.</param>
public sealed record ReviewsDto(
    ReviewSummaryDto? Summary, IReadOnlyList<ReviewDto> Reviews, bool HasMore, DisputeSummaryDto? Disputes = null);

/// <param name="LatestAtUtc">When the last one was decided.</param>
public sealed record DisputeSummaryDto(int Count, DateTimeOffset LatestAtUtc);

/// <param name="Show">Whether to ask the member for their location. The API says yes only once.</param>
public sealed record AreaPromptDto(bool Show);

/// <summary>What a listing offers: something to lend, or food to give away.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListingKind>))]
public enum ListingKind
{
    Item,
    Produce
}

/// <param name="HasExpired">Whether it is produce past its date, which people can no longer find.</param>
/// <param name="IsOnLoan">Whether someone has it. It isn't available then.</param>
public sealed record ListingSummaryDto(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool HasExpired, Guid PhotoId,
    bool IsOnLoan = false);

/// <param name="Listings">One page, newest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record MemberListingsDto(IReadOnlyList<ListingSummaryDto> Listings, bool HasMore);

/// <summary>What a member typed about a listing.</summary>
public sealed record ListingInput(
    string? Title, string? Description, string? Quantity, string? UseBy, string? Place, IReadOnlyList<IFormFile> Photos,
    IReadOnlyList<Guid> KeepPhotos);

public sealed record NearbyListingDto(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid PhotoId,
    string MemberName, bool IsOnLoan = false, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null);

/// <param name="Place">The place's full name, however it was typed.</param>
/// <param name="Listings">One page, nearest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record NearbyDto(string Place, IReadOnlyList<NearbyListingDto> Listings, bool HasMore);

public sealed record ListingDto(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds, Guid MemberId, string MemberName, bool IsYours,
    int? DistanceKm = null, bool IsPromised = false, bool IsOnLoan = false,
    ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null, int VouchCount = 0);

/// <summary>How a request stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RequestStatus>))]
public enum RequestStatus
{
    Open,
    Accepted,
    Declined,
    Expired,
    ListingRemoved,
    ListingClosed,
    MemberUnavailable
}

/// <param name="IsYours">Whether the member made the request. Otherwise they received it.</param>
/// <param name="MemberName">The other member, or null when they left.</param>
public sealed record RequestSummaryDto(
    Guid Id, Guid ListingId, string ListingTitle, RequestStatus Status, bool IsYours, string? MemberName,
    ExchangeStatus? ExchangeStatus = null, DateOnly? DueOn = null, bool IsOverdue = false, bool HasOpenClaim = false);

/// <summary>Something the member has borrowed.</summary>
/// <param name="Id">The request that led to it.</param>
/// <param name="MemberName">Who lent it, or null when they left.</param>
/// <param name="DueOn">The last day of the loan.</param>
public sealed record LoanDto(Guid Id, string ListingTitle, string? MemberName, DateOnly DueOn, bool IsOverdue);

/// <summary>How an exchange stands, once the owner said yes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExchangeStatus>))]
public enum ExchangeStatus
{
    Arranging,
    Agreed,
    Abandoned,
    Cancelled,
    OnLoan,
    Completed,

    /// <summary>After a claim, the owner said that the item isn't coming back.</summary>
    NotReturned
}

/// <summary>How something gets from its owner to whoever asked for it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HandoverMethod>))]
public enum HandoverMethod
{
    /// <summary>Whoever asked for it collects it.</summary>
    Collect,

    /// <summary>The owner brings it.</summary>
    Deliver,

    Meet
}

/// <param name="Id">The plan, to accept it by.</param>
/// <param name="IsYours">Whether the member suggested it.</param>
/// <param name="Day">The day in Ireland.</param>
/// <param name="Time">The time in Ireland.</param>
/// <param name="IsAgreed">Whether the other member accepted it.</param>
public sealed record HandoverPlanDto(
    Guid Id, bool IsYours, HandoverMethod Method, DateOnly Day, TimeOnly Time, string Place, bool IsAgreed);

/// <param name="Id">The proposal, to accept it by.</param>
/// <param name="IsYours">Whether the member proposed them.</param>
/// <param name="ReturnBy">The day a lent item comes back, or null for produce.</param>
public sealed record TermsDto(Guid Id, bool IsYours, string InReturn, DateOnly? ReturnBy);

/// <param name="Text">Empty when the message only proposes terms.</param>
/// <param name="InReturn">Part of the terms it proposes, or null when it proposes none.</param>
/// <param name="IsDeleted">Whether its author left, so that what it said is gone.</param>
public sealed record MessageDto(
    Guid Id, bool IsYours, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted = false);

/// <param name="Agreed">The terms that apply, or null.</param>
/// <param name="Proposed">Terms that wait for an answer, or null.</param>
/// <param name="ClosedByYou">Whether the member ended it, or null when it is open or the site ended it.</param>
/// <param name="Messages">Oldest first.</param>
/// <param name="YouConfirmed">Whether the member said that it changed hands.</param>
/// <param name="OtherConfirmed">Whether the other member said so.</param>
/// <param name="CanConfirm">Whether they can say so. They can't once the agreed return date has passed.</param>
/// <param name="DueOn">The last day of the loan, once it changed hands.</param>
/// <param name="ReturnedAtUtc">When the owner confirmed that the item is back.</param>
/// <param name="YourReview">What the member wrote about the other one.</param>
/// <param name="TheirReview">What the other one wrote about the member.</param>
/// <param name="WasMemberUnavailable">Whether it ended because one of the members was suspended.</param>
/// <param name="IsOtherSuspended">Whether the other member of a running loan is suspended now.</param>
/// <param name="AskedDueOn">The later due date that the borrower asks for, until the owner answers.</param>
/// <param name="HandoverPlan">How they want to hand it over, or null.</param>
public sealed record ExchangeDto(
    ExchangeStatus Status, TermsDto? Agreed, DateTimeOffset? AgreedAtUtc, TermsDto? Proposed, bool? ClosedByYou,
    DateTimeOffset? ClosedAtUtc, string? CloseReason, IReadOnlyList<MessageDto> Messages,
    bool YouConfirmed = false, bool OtherConfirmed = false, bool CanConfirm = false, DateOnly? DueOn = null, bool IsOverdue = false,
    DateTimeOffset? ReturnedAtUtc = null, ReviewDto? YourReview = null, ReviewDto? TheirReview = null,
    bool WasMemberUnavailable = false, bool IsOtherSuspended = false, IReadOnlyList<ClaimDto>? Claims = null,
    IReadOnlyList<ClaimKind>? PossibleClaims = null, bool CanGiveUp = false, DateOnly? AskedDueOn = null,
    HandoverPlanDto? HandoverPlan = null)
{
    /// <summary>Whether the members can still agree other terms, or end it.</summary>
    public bool IsBeforeHandover => Status is ExchangeStatus.Arranging or ExchangeStatus.Agreed;

    /// <summary>Whether the exchange hasn't ended.</summary>
    public bool IsOpen => IsBeforeHandover || Status == ExchangeStatus.OnLoan;

    public ClaimDto? OpenClaim => Claims?.FirstOrDefault(claim => claim.IsOpen);

    /// <summary>Whether the members can review each other, now or once a claim is closed.</summary>
    public bool HasReviews => Status is ExchangeStatus.Completed or ExchangeStatus.NotReturned;
}

/// <summary>What went wrong with a lent item.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimKind>))]
public enum ClaimKind
{
    Damaged,
    Lost,
    NotReturned
}

/// <summary>How a claim stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimStatus>))]
public enum ClaimStatus
{
    Waiting,
    Disputed,
    Settled,
    Withdrawn,
    Decided
}

/// <summary>What a moderator decided about a claim.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimDecision>))]
public enum ClaimDecision
{
    BorrowerResponsible,
    OwnerAtFault,
    Nobody
}

/// <summary>Which of the two members of a claim.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimParty>))]
public enum ClaimParty
{
    Owner,
    Borrower
}

/// <summary>What a moderator asked one of the two members.</summary>
/// <param name="IsForYou">Whether the member should answer it. Otherwise the other one should.</param>
/// <param name="Answer">Null until it is answered.</param>
public sealed record ClaimQuestionDto(
    Guid Id, bool IsForYou, string Text, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc, ClaimStatementDto? Answer);

/// <param name="IsYours">Whether the member wrote it.</param>
/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
public sealed record ClaimStatementDto(
    bool IsYours, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="ExchangeId">The loan that it is about, which shares its ID with the request.</param>
/// <param name="IsYours">Whether the member raised it. Otherwise they borrowed the item.</param>
/// <param name="MemberName">The other member, or null when they left.</param>
/// <param name="AnswerByUtc">Until when the borrower can answer before moderators decide.</param>
/// <param name="Wanted">What would put it right. Empty when the owner left before it was settled.</param>
/// <param name="WantedId">To accept it by.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Questions">Oldest first.</param>
/// <param name="Decision">What a moderator decided, or null.</param>
/// <param name="Reason">Why.</param>
/// <param name="ContactEmail">Where the member can object to the decision, or null.</param>
public sealed record ClaimDto(
    Guid Id, Guid ExchangeId, string ListingTitle, bool IsYours, string? MemberName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset AnswerByUtc, string Wanted, Guid WantedId, DateTimeOffset? ClosedAtUtc,
    IReadOnlyList<ClaimStatementDto> Statements, IReadOnlyList<ClaimQuestionDto>? Questions = null, ClaimDecision? Decision = null,
    string? Reason = null, string? ContactEmail = null)
{
    public bool IsOpen => ClosedAtUtc is null;
}

/// <param name="CanExtend">Whether it is about to expire, so that the member who made it may keep it open.</param>
/// <param name="MemberId">The other member, or null when their profile can't be seen.</param>
/// <param name="MemberName">The other member's name, or null when they left.</param>
public sealed record RequestDto(
    Guid Id, Guid ListingId, ListingKind ListingKind, string ListingTitle, string Purpose, string Timing, RequestStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc, bool IsYours, bool CanExtend, Guid? MemberId, string? MemberName,
    int? DistanceKm, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null, int VouchCount = 0);

/// <summary>What an alert is about.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlertKind>))]
public enum AlertKind
{
    RequestReceived,
    RequestAccepted,
    RequestDeclined,
    RequestExpiring,
    RequestExpired,
    ListingChanged,
    ListingRemoved,
    MessageReceived,
    TermsProposed,
    TermsAgreed,
    ExchangeAbandoned,
    ExchangeCancelled,
    HandoverConfirmed,
    LoanStarted,
    ProduceCollected,
    LoanDueSoon,
    BorrowedOverdue,
    LentOverdue,
    ListingClosed,
    ItemReturned,
    LoanExtended,
    ReviewReceived,
    ListingTakenDown,
    ReportUpheld,
    ReportDismissed,
    OwnListingTakenDown,
    WarningReceived,
    VerificationApproved,
    VerificationRejected,
    VerificationExpired,
    MemberSuspended,
    MemberUnavailable,
    AccountSuspended,
    AccountReinstated,
    ClaimRaised,
    ClaimSettled,
    ClaimDisputed,
    ClaimWithdrawn,
    ClaimChanged,
    LoanGivenUp,
    ClaimQuestion,
    ClaimDecided,
    MoreTimeAsked,
    MoreTimeDeclined,
    HandoverPlanned,
    HandoverPlanAgreed,
    VouchReceived,
    DataDownloaded,
    AffiliationRequested,
    AffiliationAccepted,
    AffiliationDeclined,
    AffiliationEndedByWholesaler,
    AffiliationEndedBySalesperson,
    LowStock,
    BackInStock,
    OrderReceived
}

/// <param name="SubjectId">The listing when it changed, the case for a report or a warning, the member's profile for a verification, a vouch or a download of their data,
/// and otherwise the request.</param>
/// <param name="ActorName">Who did it, or null when nobody did or they left.</param>
public sealed record AlertDto(
    Guid Id, AlertKind Kind, Guid SubjectId, string Title, string? ActorName, DateTimeOffset CreatedAtUtc, bool IsSeen);

/// <param name="Urgent">Every alert that still needs something done, whatever the page.</param>
public sealed record AlertsDto(IReadOnlyList<AlertDto> Urgent, IReadOnlyList<AlertDto> Alerts, bool HasMore);

public sealed record UnseenDto(int Count, IReadOnlyList<AlertDto>? Recent = null);

/// <summary>What a report is about.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportSubject>))]
public enum ReportSubject
{
    Listing,
    Member,
    Conversation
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
    Warned
}

public sealed record ReportReceivedDto(Guid CaseId);

public sealed record OwnReportDto(ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="Title">The listing's title, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when that is the member who asks or they left.</param>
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
    Escalated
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
public sealed record ReadMessageDto(
    string? AuthorName, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted = false);

/// <param name="OwnerName">Who raised it, or null when they left.</param>
/// <param name="BorrowerName">Who borrowed the item, or null when they left.</param>
/// <param name="DecidableAtUtc">From when a moderator can decide.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
public sealed record ClaimCaseSummaryDto(
    Guid Id, string ListingTitle, string? OwnerName, string? BorrowerName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset DecidableAtUtc, DateTimeOffset? ClosedAtUtc, ClaimDecision? Decision)
{
    public string Owner => OwnerName ?? "A former member";
    public string Borrower => BorrowerName ?? "A former member";

    public string Name(ClaimParty party) => party == ClaimParty.Owner ? Owner : Borrower;
}

public sealed record ClaimQueueDto(IReadOnlyList<ClaimCaseSummaryDto> Claims, bool HasMore);

/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
public sealed record ClaimCaseStatementDto(
    ClaimParty By, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="AskedBy">The moderator's account.</param>
/// <param name="Answer">Null until it is answered.</param>
public sealed record ClaimCaseQuestionDto(
    ClaimParty Of, string Text, string AskedBy, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc, ClaimCaseStatementDto? Answer);

/// <param name="ReturnBy">The return date that the members agreed first.</param>
/// <param name="DueOn">The last day of the loan, with any extensions.</param>
public sealed record ClaimLoanDto(
    ExchangeStatus Status, string? InReturn, DateOnly? ReturnBy, DateTimeOffset? AgreedAtUtc, DateTimeOffset? HandedOverAtUtc,
    DateOnly? DueOn, DateTimeOffset? ReturnedAtUtc);

public sealed record ClaimReadingDto(string AccountId, DateTimeOffset AtUtc);

/// <summary>Everything a moderator sees of a claim.</summary>
/// <param name="AskableAtUtc">From when a moderator can ask questions.</param>
/// <param name="Steps">How much happened so far. It goes back with the decision, so that nothing new goes unread.</param>
/// <param name="Reason">Why a moderator decided so, or null.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Readings">Who opened the conversation because of this claim.</param>
public sealed record ClaimCaseDto(
    ClaimCaseSummaryDto Claim, Guid OwnerId, Guid BorrowerId, string Wanted, DateTimeOffset AskableAtUtc, int Steps,
    string? Reason, string? DecidedBy, ClaimLoanDto Loan, IReadOnlyList<ClaimCaseStatementDto> Statements,
    IReadOnlyList<ClaimCaseQuestionDto> Questions, IReadOnlyList<ClaimReadingDto> Readings);

public sealed record AccountDto(IReadOnlyList<string> Roles)
{
    public bool IsAdministrator => Roles.Contains("SysAdmin");
    public bool CanModerate => IsAdministrator || Roles.Contains("Moderator");
}

/// <summary>The marketplace roles a member can choose.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommerceRole>))]
public enum CommerceRole
{
    Wholesaler,
    Retailer,
    Salesperson,
    Customer
}

public sealed record BusinessProfileDto(
    Guid Id, string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode,
    bool IsComplete, IReadOnlyList<string> MissingFields, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    string? Phone = null);

public sealed record BusinessChangeDto(
    Guid Id, DateTimeOffset ChangedAtUtc, string ChangedFields, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2,
    string Place, string? Postcode, bool IsComplete);

public sealed record CommerceProfileDto(
    IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole, bool NeedsBusinessProfile,
    BusinessProfileDto? Business, Guid? MemberId = null);

public sealed record BusinessProfileInput(
    string? Name, string? ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string? AddressLine1, string? AddressLine2, string? Place, string? Postcode, string? Phone);

/// <summary>How a salesperson's request to represent a wholesaler stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AffiliationStatus>))]
public enum AffiliationStatus
{
    Pending,
    Accepted,
    Declined,
    Ended
}

public sealed record WholesalerDirectoryItemDto(
    Guid BusinessId, string Name, string Place, Guid? AffiliationId, AffiliationStatus? AffiliationStatus);

public sealed record WholesalerSearchDto(IReadOnlyList<WholesalerDirectoryItemDto> Wholesalers, bool HasMore);

public sealed record SalespersonAffiliationDto(
    Guid Id, Guid BusinessId, string BusinessName, string Place, AffiliationStatus Status, string? Note,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);

public sealed record SalespersonAffiliationsDto(
    IReadOnlyList<SalespersonAffiliationDto> Active, IReadOnlyList<SalespersonAffiliationDto> Pending);

public sealed record WholesalerAffiliationDto(
    Guid Id, Guid SalespersonMemberId, string? SalespersonName, AffiliationStatus Status, string? Note,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);

public sealed record WholesalerAffiliationsDto(
    Guid? BusinessId, string? BusinessName, bool IsBusinessComplete,
    IReadOnlyList<WholesalerAffiliationDto> Pending, IReadOnlyList<WholesalerAffiliationDto> Active);

public sealed record EmailPreferencesDto(
    bool RequestsAndMessages,
    bool LoansAndReturns,
    bool ReviewsAndVouches,
    bool ReportsAndClaims,
    bool Business);

/// <summary>An answer that carries nothing but its status.</summary>
public sealed record Done
{
    public static readonly Done Value = new();
}

/// <param name="Status"><see langword="null" /> when the API could not be reached.</param>
/// <param name="Value">The answer, or null when the request failed.</param>
/// <param name="Errors">What to correct, by field, when the status is 400.</param>
public sealed record ApiResult<T>(
    HttpStatusCode? Status, T? Value, IReadOnlyDictionary<string, string[]>? Errors = null) where T : class;

public sealed record SellerCatalogueDto(bool Complete, SellerProductDto[] Products, CategoryDto[] Categories);
public sealed record SellerProductDto(Guid Id, string Name, string Sku, string Unit, int MinimumOrderQuantity,
    Guid CategoryId, string State, bool PublishOnCompletion, string Description, string Version, Guid[] ImageIds, int Sellable, string StockStatus,
    string? Brand = null, string? Tags = null, string? Highlights = null, string? Specifications = null);
public sealed record CategoryDto(Guid Id, string Path, string? Name = null, Guid? ParentId = null, int Count = 0);
public sealed record ProductCreatedDto(Guid Id);
public sealed record DraftInput(string? Name, string? Sku, string? Description, string? Unit, int MinimumOrderQuantity,
    Guid? CategoryId, string? NewCategory, bool PublishOnCompletion, string? Version = null,
    string? Brand = null, string? Tags = null, string? Highlights = null, string? Specifications = null);

public sealed record PriceRowDto(CommerceRole? Role, int Quantity, decimal Price);
public sealed record PriceChangeDto(string Version, decimal UnitPrice, decimal VatRate, decimal? SalePrice,
    DateOnly? SaleFrom, DateOnly? SaleUntil, PriceRowDto[] Tiers);
public sealed record UnitBreakDto(int Quantity, decimal UnitPrice);
public sealed record BuyerPriceDto(decimal UnitPrice, bool Sale, string VatLabel, UnitBreakDto[] Tiers);
public sealed record PricePreviewDto(CommerceRole Role, BuyerPriceDto Price);
public sealed record SellerPricingDto(string Name, string Version, CommerceRole SellerRole, int MinimumOrderQuantity,
    decimal? UnitPrice, bool NoVat, decimal VatRate, decimal? SalePrice, DateOnly? SaleFrom, DateOnly? SaleUntil,
    PriceRowDto[] Tiers, PricePreviewDto[]? Preview);

public sealed record InventoryDto(string Name, string Sku, string Unit, string Version, string StockStatus,
    int Available, int Reserved, int Incoming, int Sellable, int LowStockThreshold, bool AutoHide, DateTimeOffset? StockUpdatedAtUtc);
public sealed record StockInput(string Version, int Available, int LowStockThreshold, bool AutoHide);

public sealed record DeliveryDto(Guid Version, bool Collection, Dictionary<string, decimal?> Fees);

public sealed record SearchCardDto(Guid Id, string Name, Guid ImageId, string Seller, CommerceRole SellerRole,
    decimal? Rating, decimal UnitPrice, string VatLabel, bool Sale, string Unit, int MinimumOrderQuantity, string StockStatus);
public sealed record SearchPageDto(SearchCardDto[] Products, int Total, bool HasMore, string[] Counties, CategoryDto[] Categories);

public sealed record SellerDto(Guid Id, CommerceRole Role, string Name, string ContactEmail, bool IsNotVatRegistered,
    string? VatNumber, string AddressLine1, string? AddressLine2, string Place, string? Postcode, DateTimeOffset JoinedAtUtc,
    string? Phone = null);
public sealed record SellerProfileDto(SellerDto Business, bool Collection, Dictionary<string, decimal> Fees);
public sealed record ProductDetailsDto(Guid Id, string Name, string Description, string? Brand, string? Highlights,
    string? Specifications, string Unit, int MinimumOrderQuantity, string StockStatus, Guid[] Images,
    int Quantity, BuyerPriceDto Price, SellerProfileDto Seller, CategoryDto[] Breadcrumbs, bool Subscribed, bool IsYours = false);
public sealed record RestockDto(Guid ProductId, string? Name, DateTimeOffset RequestedAtUtc);

/// <summary>What stands in the way of buying a line in the cart. Withdrawn and sold-out lines aren't counted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CartProblem>))]
public enum CartProblem
{
    Withdrawn,
    SoldOut,
    ShortStock,
    BelowMinimum
}

/// <param name="PriceSeen">The price that the buyer last saw, if it is different now.</param>
/// <param name="Left">How many are left, if that is fewer than the buyer wants.</param>
public sealed record CartLineDto(
    Guid ProductId, string Name, string Unit, Guid? ImageId, int Quantity, int? MinimumOrderQuantity,
    decimal? UnitPrice, string? VatLabel, decimal? PriceSeen, decimal? Total, CartProblem? Problem, int? Left);

/// <param name="Name">Null when the seller doesn't trade any more, or not with this buyer.</param>
/// <param name="IsOnHold">Whether the seller stopped this buyer from placing new orders.</param>
public sealed record CartSellerDto(
    Guid BusinessId, string? Name, CommerceRole? Role, string? ContactEmail, PaymentTerm? Term, bool IsOnHold, CartLineDto[] Lines, decimal Subtotal);

public sealed record CartDto(CartSellerDto[] Sellers, decimal Total);

public sealed record CartCountDto(int Count);

/// <summary>When an invoice is due.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentTerm>))]
public enum PaymentTerm
{
    DueOnReceipt,
    Net7,
    Net14,
    Net30,
    Net60
}

/// <summary>Whether a buyer can order from a seller. A blocked buyer doesn't see the seller's products either.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BuyerStatus>))]
public enum BuyerStatus
{
    Active,
    OnHold,
    Blocked
}

[JsonConverter(typeof(JsonStringEnumConverter<LimitChoice>))]
public enum LimitChoice
{
    Standard,
    Unlimited,
    Own
}

/// <param name="Name">Null when the buyer left coop-market.</param>
/// <param name="OldestUnpaidOn">When the oldest unpaid invoice was sent.</param>
/// <param name="Term">Null for what the seller set for everyone.</param>
public sealed record BuyerDto(
    Guid Id, string? Name, PaymentTerm? Term, LimitChoice LimitChoice, decimal? CreditLimit, BuyerStatus Status,
    decimal Owed = 0, int UnpaidInvoices = 0, DateOnly? OldestUnpaidOn = null);

public sealed record CreditDto(
    PaymentTerm BusinessTerm, PaymentTerm PrivateTerm, decimal? CreditLimit, BuyerDto[] Buyers, bool HasMore);

/// <summary>What stands in the way of ordering from one seller.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CheckoutProblem>))]
public enum CheckoutProblem
{
    Lines,
    OnHold,
    NotForPrivateCustomers,
    CountyNeeded,
    NoDelivery,
    OverCreditLimit
}

public sealed record VatShareDto(decimal Rate, decimal Net, decimal Amount);

/// <param name="Goods">All lines together, with or without VAT like the prices.</param>
/// <param name="DeliveryFee">What the buyer pays for delivery, with VAT.</param>
/// <param name="Net">Goods and delivery without VAT.</param>
/// <param name="Vats">One for each rate. Empty when the seller isn't registered for VAT.</param>
public sealed record OrderTotalsDto(
    decimal Goods, decimal DeliveryFee, decimal Net, decimal Vat, decimal Total, VatShareDto[] Vats);

/// <param name="Counties">Where the seller delivers to.</param>
/// <param name="Totals">Null while something on the lines or about the delivery is still wrong.</param>
/// <param name="CreditLeft">How much more the buyer may owe this seller, when that is too little.</param>
public sealed record SellerReviewDto(
    CartSellerDto Cart, string? Phone, bool CanCollect, bool Collects, string[] Counties, OrderTotalsDto? Totals, DateOnly? DueOn,
    CheckoutProblem? Problem, decimal? CreditLeft);

/// <param name="Fingerprint">Stands for everything the buyer agrees to. Null when it can't be ordered like this.</param>
public sealed record CheckoutReviewDto(
    SellerReviewDto[] Sellers, decimal? Total, bool PricesIncludeVat, bool NeedsBusinessProfile, string? Fingerprint);

public sealed record ContactDto(
    string? Name, string? Phone, string? Line1, string? Line2, string? Town, string? County, string? Postcode);

public sealed record CheckoutContactDto(ContactDto Contact, string[] Counties);

public sealed record PlaceOrderInput(
    Guid CheckoutId, string? Fingerprint, ContactDto Contact, Guid[] CollectFrom, string? Reference, DateOnly? WishedOn,
    bool SaveContact);

[JsonConverter(typeof(JsonStringEnumConverter<OrderStatus>))]
public enum OrderStatus
{
    Placed
}

[JsonConverter(typeof(JsonStringEnumConverter<InvoiceStatus>))]
public enum InvoiceStatus
{
    Unpaid
}

/// <param name="IsYours">Whether the member bought it. Otherwise they sold it.</param>
/// <param name="OtherName">The seller for the buyer, and the buyer for the seller.</param>
public sealed record OrderSummaryDto(
    Guid Id, long Number, bool IsYours, string OtherName, decimal Total, DateTimeOffset PlacedAtUtc, OrderStatus Status,
    InvoiceStatus InvoiceStatus, DateOnly DueOn);

/// <summary>A buyer or seller as they were when the order was placed.</summary>
public sealed record PartyDto(
    string Name, string? AddressLine1, string? AddressLine2, string? Town, string? Postcode, string? VatNumber, string? Email,
    string? Phone);

public sealed record OrderLineDto(
    string Name, string Sku, string Unit, int Quantity, decimal UnitPrice, decimal? VatRate, decimal Total);

public sealed record InvoiceDto(int Number, DateOnly IssuedOn, DateOnly DueOn, InvoiceStatus Status);

/// <param name="BuyerId">Only for the seller.</param>
/// <param name="DeliverTo">Null when the buyer collects it.</param>
public sealed record OrderDto(
    Guid Id, long Number, bool IsYours, OrderStatus Status, DateTimeOffset PlacedAtUtc, Guid? BuyerId, PartyDto Seller, PartyDto Buyer,
    ContactDto? DeliverTo, string? Reference, DateOnly? WishedOn, PaymentTerm Term, bool PricesIncludeVat, decimal Goods,
    decimal DeliveryFee, decimal Net, decimal Vat, decimal Total, OrderLineDto[] Lines, VatShareDto[] Vats, InvoiceDto Invoice);
