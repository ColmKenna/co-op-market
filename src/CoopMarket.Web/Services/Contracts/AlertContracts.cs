using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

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
    OrderReceived,
    OrderProcessing,
    OrderDispatched,
    OrderDelivered,
    OrderCancelled,
    PaymentRecorded,
    PaymentUndone,
    CreditNoteIssued,
    PaymentOverdue,
    HoldSuggested,
    ReceiptConfirmed,
    DisputeRaised,
    DisputeMessage,
    DisputeClosing,
    DisputeClosed,
    PurchaseWithdrawn,
    RatingAsked,
    OwnRatingTakenDown,
    SharingPaymentReceived,
    PayoutSetupNeeded,
    PayoutFailed,
    RefundStarted,
    ProjectCommitmentReceived,
    ProjectClosed,
    ProjectReviewReceived,
    ProjectCancelled,
    ProjectWaitlistJoined,
    ProjectCommitmentWithdrawn,
    ProjectSpotOpened,
    ListingAvailableAgain,
    BuyingGroupJoined,
    BulkPurchaseRequestReceived,
    BulkPurchaseNoOffers,
    BuyingGroupDissolved,
    GroupOfferReceived,
    GroupOfferRevised,
    BuyingGroupExpired
}

/// <param name="SubjectId">The listing when it changed, the case for a report or a warning, the member's profile for a verification, a vouch or a download of their data,
/// and otherwise the request.</param>
/// <param name="ActorName">Who did it, or null when nobody did or they left.</param>
public sealed record AlertDto(
    Guid Id, AlertKind Kind, Guid SubjectId, string Title, string? ActorName, DateTimeOffset CreatedAtUtc, bool IsSeen);

/// <param name="Urgent">Every alert that still needs something done, whatever the page.</param>
public sealed record AlertsDto(IReadOnlyList<AlertDto> Urgent, IReadOnlyList<AlertDto> Alerts, bool HasMore);

public sealed record UnseenDto(int Count, IReadOnlyList<AlertDto>? Recent = null);

public sealed record EmailPreferencesDto(
    bool RequestsAndMessages,
    bool LoansAndReturns,
    bool ReviewsAndVouches,
    bool ReportsAndClaims,
    bool Business);
