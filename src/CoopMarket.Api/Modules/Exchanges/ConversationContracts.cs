using CoopMarket.Api.Modules.Exchanges.Data;

namespace CoopMarket.Api.Modules.Exchanges;

internal sealed record MessageRequest(string? Text);

/// <param name="InReturn">What the seeker gives in return.</param>
/// <param name="ReturnBy">The day a lent item comes back, such as 2026-12-31. Ignored for produce.</param>
/// <param name="Amount">Optional amount in euro, using a decimal point.</param>
internal sealed record ProposalRequest(string? InReturn, string? ReturnBy, string? Amount = null);

internal sealed record CheckoutRequest(Guid TermsId);

/// <param name="Reason">Why. Needed once terms are agreed.</param>
internal sealed record ClosingRequest(string? Reason);

/// <param name="DueOn">The new last day of the loan, such as 2026-12-31.</param>
internal sealed record ExtensionRequest(string? DueOn);

/// <param name="Method">Collect, Deliver or Meet.</param>
/// <param name="Day">The day in Ireland, such as 2026-12-31.</param>
/// <param name="Time">The time in Ireland, such as 18:30.</param>
/// <param name="Place">Where, in the member's words.</param>
internal sealed record HandoverPlanRequest(string? Method, string? Day, string? Time, string? Place);

/// <param name="Id">The plan, to accept it by.</param>
/// <param name="IsYours">Whether whoever asks suggested it.</param>
/// <param name="Method">How it is handed over.</param>
/// <param name="Day">The day in Ireland.</param>
/// <param name="Time">The time in Ireland.</param>
/// <param name="Place">Where, in the member's words.</param>
/// <param name="IsAgreed">Whether the other member accepted it.</param>
internal sealed record HandoverPlanResponse(
    Guid Id, bool IsYours, HandoverMethod Method, DateOnly Day, TimeOnly Time, string Place, bool IsAgreed);

/// <param name="TermsId">The agreed terms that the member saw when they confirmed.</param>
internal sealed record HandoverRequest(Guid TermsId);

/// <param name="Id">The request that led to the loan.</param>
/// <param name="ListingTitle">What is on loan.</param>
/// <param name="MemberName">Who lent it, or null when they left.</param>
/// <param name="DueOn">The last day of the loan.</param>
/// <param name="IsOverdue">Whether that day has passed.</param>
internal sealed record LoanResponse(Guid Id, string ListingTitle, string? MemberName, DateOnly DueOn, bool IsOverdue);

/// <param name="Id">The proposal, to accept it by.</param>
/// <param name="IsYours">Whether whoever asks proposed them.</param>
/// <param name="InReturn">What the seeker gives in return.</param>
/// <param name="ReturnBy">The day a lent item comes back, or null for produce.</param>
/// <param name="AmountCents">What the seeker pays, or null for no money.</param>
/// <param name="NetCents">What the sharer gets of it, without the platform's commission.</param>
internal sealed record TermsResponse(
    Guid Id, bool IsYours, string InReturn, DateOnly? ReturnBy, int? AmountCents, int? NetCents);

/// <param name="Id">The message.</param>
/// <param name="IsYours">Whether whoever asks wrote it.</param>
/// <param name="Text">What it says. Empty when it only proposes terms.</param>
/// <param name="InReturn">Part of the terms it proposes, or null when it proposes none.</param>
/// <param name="ReturnBy">Part of the terms it proposes.</param>
/// <param name="SentAtUtc">When it was sent.</param>
/// <param name="IsDeleted">Whether its author left, so that what it said is gone.</param>
internal sealed record MessageResponse(
    Guid Id, bool IsYours, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted, int? AmountCents = null);

/// <param name="Status">How the exchange stands.</param>
/// <param name="Agreed">The terms that apply, or null.</param>
/// <param name="AgreedAtUtc">When both had accepted them.</param>
/// <param name="Proposed">Terms that wait for an answer, or null. Until then, the agreed ones apply.</param>
/// <param name="ClosedByYou">Whether whoever asks ended the exchange, or null when it is open or the site ended it.</param>
/// <param name="ClosedAtUtc">When it ended.</param>
/// <param name="CloseReason">Why it ended, if the member said.</param>
/// <param name="YouConfirmed">Whether whoever asks said that it changed hands.</param>
/// <param name="OtherConfirmed">Whether the other member said so.</param>
/// <param name="CanConfirm">Whether they can say so. They can't once the agreed return date has passed.</param>
/// <param name="DueOn">The last day of the loan, once it changed hands.</param>
/// <param name="IsOverdue">Whether that day has passed.</param>
/// <param name="ReturnedAtUtc">When the owner confirmed that the item is back.</param>
/// <param name="WasMemberUnavailable">Whether it ended because one of the members was suspended.</param>
/// <param name="IsOtherSuspended">Whether the other member of a running loan is suspended now.</param>
/// <param name="YourReview">What whoever asks wrote about the other member, or null.</param>
/// <param name="TheirReview">What the other member wrote about them, or null.</param>
/// <param name="Messages">Oldest first.</param>
/// <param name="Claims">What the owner claimed about the loan, newest first.</param>
/// <param name="PossibleClaims">What whoever asks could claim now.</param>
/// <param name="CanGiveUp">Whether whoever asks may close the loan, because the item isn't coming back.</param>
/// <param name="AskedDueOn">The later last day that the borrower asks for, until the owner answers.</param>
/// <param name="HandoverPlan">How they want to hand it over, or null.</param>
/// <param name="CommissionPercent">How much of the money in new terms the platform keeps.</param>
/// <param name="Payouts">Whether the owner, when they ask, can get the money in this exchange. Null when there is none to get.</param>
internal sealed record ExchangeResponse(
    ExchangeStatus Status, TermsResponse? Agreed, DateTimeOffset? AgreedAtUtc, TermsResponse? Proposed, bool? ClosedByYou,
    DateTimeOffset? ClosedAtUtc, string? CloseReason, bool YouConfirmed, bool OtherConfirmed, bool CanConfirm,
    DateOnly? DueOn, bool IsOverdue, DateTimeOffset? ReturnedAtUtc, bool WasMemberUnavailable, bool IsOtherSuspended, ReviewResponse? YourReview, ReviewResponse? TheirReview,
    IReadOnlyList<MessageResponse> Messages, IReadOnlyList<ClaimResponse> Claims, IReadOnlyList<ClaimKind> PossibleClaims,
    bool CanGiveUp, DateOnly? AskedDueOn, HandoverPlanResponse? HandoverPlan, PaymentResponse? Payment, bool PaymentsEnabled,
    decimal CommissionPercent, PayoutStatus? Payouts);
