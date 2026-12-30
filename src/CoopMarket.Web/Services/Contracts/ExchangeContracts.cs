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
/// <param name="AmountCents">What the member who asked pays, in euro cents, or null when no money is involved.</param>
/// <param name="NetCents">What the owner gets of it, without the platform's commission.</param>
public sealed record TermsDto(
    Guid Id, bool IsYours, string InReturn, DateOnly? ReturnBy, int? AmountCents = null, int? NetCents = null)
{
    /// <summary>What the platform keeps of the money, or 0.</summary>
    public int CommissionCents => AmountCents - NetCents ?? 0;
}

/// <summary>The money in the agreed terms.</summary>
/// <param name="PlatformShareCents">What the platform keeps, without what goes back.</param>
/// <param name="NetCents">What the owner gets, once it is paid, without what goes back.</param>
/// <param name="CheckoutOpen">Whether a payment page is open, so that it could still be paid there.</param>
/// <param name="PassedOnAtUtc">When the owner's part went to their account at Stripe, or null while it waits.</param>
/// <param name="Refunds">What goes back to whoever paid, oldest first.</param>
public sealed record SharingPaymentDto(
    int GrossCents, int? PlatformShareCents = null, int? NetCents = null, DateTimeOffset? PaidAtUtc = null, bool CheckoutOpen = false,
    DateTimeOffset? PassedOnAtUtc = null, IReadOnlyList<SharingRefundDto>? Refunds = null)
{
    /// <summary>What can still go back.</summary>
    public int RefundableCents => PaidAtUtc is null ? 0 : GrossCents - (Refunds?.Sum(refund => refund.Cents) ?? 0);
}

/// <param name="RefundedAtUtc">When Stripe confirmed it, or null.</param>
public sealed record SharingRefundDto(int Cents, RefundStatus Status, DateTimeOffset? RefundedAtUtc = null);

/// <summary>How a refund stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RefundStatus>))]
public enum RefundStatus
{
    Started,
    Refunded,

    /// <summary>It waits for a moderator.</summary>
    Failed,

    /// <summary>It failed, and a moderator dealt with it another way.</summary>
    Settled
}

/// <summary>A refund that failed, for a moderator.</summary>
/// <param name="ExchangeId">What the payment is called at Stripe.</param>
/// <param name="OwnerName">Who was paid, or null when they left.</param>
/// <param name="PayerName">Who should get the money back, or null when they left.</param>
/// <param name="IsShareGone">Whether Stripe couldn't take the money back from the owner. Otherwise it couldn't refund the payer.</param>
public sealed record FailedRefundDto(
    Guid Id, Guid ExchangeId, string ListingTitle, string? OwnerName, string? PayerName, int Cents, bool IsShareGone,
    DateTimeOffset FailedAtUtc)
{
    public string Owner => OwnerName ?? "A former member";
    public string Payer => PayerName ?? "A former member";
}

public sealed record FailedRefundsDto(IReadOnlyList<FailedRefundDto> Refunds, bool HasMore);

/// <summary>Whether a member can get the money that others pay them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PayoutStatus>))]
public enum PayoutStatus
{
    NotStarted,
    Unfinished,
    Checking,
    Ready,
    Refused
}

/// <param name="IsAvailable">Whether members can use payouts at all.</param>
/// <param name="WaitingCents">What others paid the member for things that changed hands, and that isn't passed on to them yet.</param>
/// <param name="FailedAtUtc">When the last payment into their bank account failed, or null when it didn't.</param>
public sealed record PayoutsDto(bool IsAvailable, PayoutStatus Status, long WaitingCents = 0, DateTimeOffset? FailedAtUtc = null);

/// <param name="Url">Where the member continues. It works once.</param>
public sealed record PayoutLinkDto(string Url);

/// <param name="Url">Where to pay, or null when it is paid already.</param>
public sealed record SharingCheckoutDto(string? Url);

/// <param name="Text">Empty when the message only proposes terms.</param>
/// <param name="InReturn">Part of the terms it proposes, or null when it proposes none.</param>
/// <param name="IsDeleted">Whether its author left, so that what it said is gone.</param>
/// <param name="AmountCents">The money in the terms it proposes, in euro cents, or null.</param>
public sealed record MessageDto(
    Guid Id, bool IsYours, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted = false,
    int? AmountCents = null);

/// <param name="Agreed">The terms that apply, or null.</param>
/// <param name="Proposed">Terms that wait for an answer, or null.</param>
/// <param name="ClosedByYou">Whether the member ended it, or null when it is open or the site ended it.</param>
/// <param name="Messages">Oldest first.</param>
/// <param name="YouConfirmed">Whether the member said that it changed hands.</param>
/// <param name="OtherConfirmed">Whether the other member said so.</param>
/// <param name="CanConfirm">Whether they can say so. They can't until agreed money is paid, or once the agreed return date has passed.</param>
/// <param name="DueOn">The last day of the loan, once it changed hands.</param>
/// <param name="ReturnedAtUtc">When the owner confirmed that the item is back.</param>
/// <param name="YourReview">What the member wrote about the other one.</param>
/// <param name="TheirReview">What the other one wrote about the member.</param>
/// <param name="WasMemberUnavailable">Whether it ended because one of the members was suspended.</param>
/// <param name="IsOtherSuspended">Whether the other member of a running loan is suspended now.</param>
/// <param name="AskedDueOn">The later due date that the borrower asks for, until the owner answers.</param>
/// <param name="HandoverPlan">How they want to hand it over, or null.</param>
/// <param name="Payment">The money in the agreed terms, or null when they include none.</param>
/// <param name="PaymentsEnabled">Whether terms can include money.</param>
/// <param name="CommissionPercent">How much of the money in new terms the platform keeps.</param>
public sealed record ExchangeDto(
    ExchangeStatus Status, TermsDto? Agreed, DateTimeOffset? AgreedAtUtc, TermsDto? Proposed, bool? ClosedByYou,
    DateTimeOffset? ClosedAtUtc, string? CloseReason, IReadOnlyList<MessageDto> Messages,
    bool YouConfirmed = false, bool OtherConfirmed = false, bool CanConfirm = false, DateOnly? DueOn = null, bool IsOverdue = false,
    DateTimeOffset? ReturnedAtUtc = null, ReviewDto? YourReview = null, ReviewDto? TheirReview = null,
    bool WasMemberUnavailable = false, bool IsOtherSuspended = false, IReadOnlyList<ClaimDto>? Claims = null,
    IReadOnlyList<ClaimKind>? PossibleClaims = null, bool CanGiveUp = false, DateOnly? AskedDueOn = null,
    HandoverPlanDto? HandoverPlan = null, SharingPaymentDto? Payment = null, bool PaymentsEnabled = false,
    PayoutStatus? Payouts = null, decimal CommissionPercent = 0)
{
    public bool IsPaid => Payment is { PaidAtUtc: not null };

    /// <summary>Whether the owner, who sees this, must do something before they can get the money.</summary>
    public bool NeedsPayouts => Payouts is PayoutStatus.NotStarted or PayoutStatus.Unfinished or PayoutStatus.Refused;

    /// <summary>Whether nothing can change hands yet, because the agreed money isn't paid.</summary>
    public bool AwaitsPayment => Status == ExchangeStatus.Agreed && Payment is { PaidAtUtc: null };

    /// <summary>Whether the proposed terms can't be accepted, because another amount is paid or could still be paid.</summary>
    public bool IsProposalBlocked =>
        Proposed is { } proposed && Payment is { } payment && (IsPaid || payment.CheckoutOpen) &&
        proposed.AmountCents != payment.GrossCents;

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
