using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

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

/// <param name="CanExtend">Whether it is about to expire, so that the member who made it may keep it open.</param>
/// <param name="MemberId">The other member, or null when their profile can't be seen.</param>
/// <param name="MemberName">The other member's name, or null when they left.</param>
public sealed record RequestDto(
    Guid Id, Guid ListingId, ListingKind ListingKind, string ListingTitle, string Purpose, string Timing, RequestStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc, bool IsYours, bool CanExtend, Guid? MemberId, string? MemberName,
    int? DistanceKm, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null, int VouchCount = 0);
