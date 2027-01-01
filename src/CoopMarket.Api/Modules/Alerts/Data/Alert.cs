using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Alerts.Data;

/// <summary>What happened. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlertKind>))]
public enum AlertKind
{
    RequestReceived = 0,
    RequestAccepted = 1,
    RequestDeclined = 2,

    /// <summary>Urgent, until the request is extended, answered or closed.</summary>
    RequestExpiring = 3,

    RequestExpired = 4,

    /// <summary>
    ///     The only kind whose subject is a listing. The others are about a request or its exchange, which share an ID,
    ///     a moderator's case from <see cref="ReportUpheld" /> on, the
    ///     member's own profile from <see cref="VerificationApproved" /> on, or a claim from <see cref="ClaimRaised" /> on.
    /// </summary>
    ListingChanged = 5,

    /// <summary>A request closed because its listing was deleted.</summary>
    ListingRemoved = 6,

    /// <summary>Stands for every message since the member last looked.</summary>
    MessageReceived = 7,

    TermsProposed = 8,
    TermsAgreed = 9,
    ExchangeAbandoned = 10,
    ExchangeCancelled = 11,

    /// <summary>The other member says that it changed hands, and waits for this one to say so.</summary>
    HandoverConfirmed = 12,

    LoanStarted = 13,

    /// <summary>Both members confirmed that produce was collected.</summary>
    ProduceCollected = 14,

    /// <summary>For the borrower. Urgent, until the item is returned.</summary>
    LoanDueSoon = 15,

    /// <summary>For the borrower. Urgent, until the item is returned.</summary>
    BorrowedOverdue = 16,

    /// <summary>For the owner. Urgent, until the item is returned.</summary>
    LentOverdue = 17,

    /// <summary>A request closed because someone else collected the produce.</summary>
    ListingClosed = 18,

    /// <summary>For the borrower. The owner confirmed that the item is back.</summary>
    ItemReturned = 19,

    /// <summary>For the borrower. The owner chose a later due date.</summary>
    LoanExtended = 20,

    ReviewReceived = 21,

    /// <summary>A request closed because a moderator removed the listing. Still about the request.</summary>
    ListingTakenDown = 22,

    /// <summary>For whoever reported something. The actor is the member they reported.</summary>
    ReportUpheld = 23,

    /// <inheritdoc cref="ReportUpheld" />
    ReportDismissed = 24,

    /// <summary>For the owner of a listing that a moderator removed.</summary>
    OwnListingTakenDown = 25,

    WarningReceived = 26,

    /// <summary>This kind and the next two are about the member's own profile.</summary>
    VerificationApproved = 27,

    VerificationRejected = 28,

    /// <summary>Nobody decided in time, so the evidence was deleted.</summary>
    VerificationExpired = 29,

    /// <summary>For the other member of a loan. The loan carries on. This kind and the next are about the request again.</summary>
    MemberSuspended = 30,

    /// <summary>A request or arrangement closed, because the actor was suspended. It doesn't say so.</summary>
    MemberUnavailable = 31,

    /// <summary>For the member who was suspended.</summary>
    AccountSuspended = 32,

    AccountReinstated = 33,

    /// <summary>
    ///     For the borrower. Urgent, until they answer or the claim closes. Sent again when the owner asks for something
    ///     else before that. This kind and the next four are about a claim.
    /// </summary>
    ClaimRaised = 34,

    /// <summary>For the owner. The borrower accepted what they asked for, which settles the claim.</summary>
    ClaimSettled = 35,

    /// <summary>For the owner. The borrower disagrees.</summary>
    ClaimDisputed = 36,

    /// <summary>For the borrower.</summary>
    ClaimWithdrawn = 37,

    /// <summary>For the borrower, once they disagreed. The owner asks for something else.</summary>
    ClaimChanged = 38,

    /// <summary>For the borrower. The owner closed the loan, because the item isn't coming back. This is about the request again.</summary>
    LoanGivenUp = 39,

    /// <summary>For either member of a claim. A moderator asks them something. Urgent until they answer.</summary>
    ClaimQuestion = 40,

    /// <summary>For both members. A moderator decided their claim.</summary>
    ClaimDecided = 41,

    /// <summary>For the owner. The borrower asks for a later due date. This kind and the next are about the request again.</summary>
    MoreTimeAsked = 42,

    /// <summary>For the borrower. The due date stays as it was.</summary>
    MoreTimeDeclined = 43,

    /// <summary>The other member suggests how, when and where to hand it over, or changes that.</summary>
    HandoverPlanned = 44,

    /// <summary>The other member accepted this one's plan.</summary>
    HandoverPlanAgreed = 45,

    /// <summary>Another member vouches for this one. It is about the member's own profile.</summary>
    VouchReceived = 46,

    /// <summary>Someone signed in as this member downloaded a copy of their data. It is about the member's own profile.</summary>
    DataDownloaded = 47,

    /// <summary>For a wholesaler. A salesperson asked to represent their business.</summary>
    AffiliationRequested = 48,

    /// <summary>For a salesperson. A wholesaler accepted their request.</summary>
    AffiliationAccepted = 49,

    /// <summary>For a salesperson. A wholesaler declined their request.</summary>
    AffiliationDeclined = 50,

    /// <summary>For a salesperson. A wholesaler ended their affiliation.</summary>
    AffiliationEndedByWholesaler = 51,

    /// <summary>For a wholesaler. A salesperson ended their affiliation or withdrew a waiting request.</summary>
    AffiliationEndedBySalesperson = 52,
    LowStock = 53,
    BackInStock = 54,

    /// <summary>For a seller. Someone ordered from them. It is about the order.</summary>
    OrderReceived = 55,

    /// <summary>For a buyer, like the next three. The title is the whole message, and it is about the order.</summary>
    OrderProcessing = 56,
    OrderDispatched = 57,
    OrderDelivered = 58,
    OrderCancelled = 59,

    /// <summary>For a buyer, like the next two. The title is the whole message, and it is about the order. So for the last two too.</summary>
    PaymentRecorded = 60,
    PaymentUndone = 61,
    CreditNoteIssued = 62,

    /// <summary>For the buyer and the seller. An invoice wasn't paid in time.</summary>
    PaymentOverdue = 63,

    /// <summary>For a seller. A buyer is a week late, so the seller may want to stop their orders.</summary>
    HoldSuggested = 64,

    /// <summary>For a seller, like the next one. The title is the whole message, and it is about the order. So for the rest too.</summary>
    ReceiptConfirmed = 65,
    DisputeRaised = 66,

    /// <summary>For the other side of a dispute.</summary>
    DisputeMessage = 67,

    /// <summary>For both sides, a week before a dispute closes because nobody writes.</summary>
    DisputeClosing = 68,

    /// <summary>For the seller when the buyer closed it, and otherwise for both.</summary>
    DisputeClosed = 69,

    /// <summary>For a seller. A private customer changed their mind.</summary>
    PurchaseWithdrawn = 70,

    /// <summary>For both sides of an order that completed.</summary>
    RatingAsked = 71,

    /// <summary>A moderator removed a rating that the member wrote. It is about the case, and the title says which rating.</summary>
    OwnRatingTakenDown = 72,
    SharingPaymentReceived = 73,

    /// <summary>Someone paid the member, who has to set up payouts before they get the money. Sent instead of <see cref="SharingPaymentReceived" />.</summary>
    PayoutSetupNeeded = 74,

    /// <summary>The member's money can't get to their bank account. It is about the member.</summary>
    PayoutFailed = 75,

    /// <summary>What was paid is on its way back to the seeker. Both members are told.</summary>
    RefundStarted = 76,

    /// <summary>For a project organiser. A member committed to help with their project.</summary>
    ProjectCommitmentReceived = 77,

    /// <summary>For committed volunteers. The organiser closed the completed project, unlocking reviews.</summary>
    ProjectClosed = 78,

    /// <summary>For a project organiser or volunteer. The other reviewed them after a closed project.</summary>
    ProjectReviewReceived = 79,

    /// <summary>For committed or waitlisted volunteers. The organiser cancelled the project.</summary>
    ProjectCancelled = 80,

    /// <summary>For a project organiser. A member joined the waiting list for a full project.</summary>
    ProjectWaitlistJoined = 81,

    /// <summary>For a project organiser. A volunteer withdrew their commitment before the project date.</summary>
    ProjectCommitmentWithdrawn = 82,

    /// <summary>For waitlisted members. A place opened up on a previously full project.</summary>
    ProjectSpotOpened = 83,

    /// <summary>For members who registered interest in an on-loan item. The loan closed and the item is available again.</summary>
    ListingAvailableAgain = 84,
    BuyingGroupJoined = 85,
    BulkPurchaseRequestReceived = 86,
    BulkPurchaseNoOffers = 87,
    BuyingGroupDissolved = 88,
    GroupOfferReceived = 89,
    GroupOfferRevised = 90,
    BuyingGroupExpired = 91,
    GroupVotingOpened = 92,
    GroupOfferSelected = 93,
    GroupCommitmentRequested = 94,
    GroupCommitmentExcluded = 95,
    GroupMoqShortfall = 96,
    GroupMoqShortfallSeller = 97,
    GroupOrderCreated = 98,
    GroupOrderDispatched = 99,
    GroupOrderDelivered = 100,
    GroupOrderCompleted = 101,
    GroupOrderCompletedSeller = 102,
    GroupOrderDisputeRaised = 103,
    MeetingRequested = 104,
    MeetingCancelled = 105,
    MeetingAccepted = 106,
    MeetingDeclined = 107,
    MeetingRescheduled = 108,
    MeetingExpired = 109,
    MeetingLogReminder = 110,
    ProductProposedToRetailer = 111,
    TerritoryUpdated = 112,
    TerritoryAssigned = 113,
    TerritoryUnassigned = 114,
    LocationPrimaryAssigned = 115,
    LocationPrimaryUnassigned = 116,
    LocationSelfAssigned = 117,
    LocationSelfAssignedOutOfTerritory = 118,
    LocationAssignmentRemovedBySalesperson = 119
}

/// <summary>Something a member should know about.</summary>
internal sealed class Alert
{
    public const int TitleMaxLength = 200;

    /// <summary>Chosen by the sender, so that delivering the same alert twice makes one.</summary>
    public required Guid Id { get; init; }

    /// <summary>Who it is for.</summary>
    public required Guid MemberId { get; init; }

    public required AlertKind Kind { get; init; }

    /// <summary>What to open.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>The listing's title at the time. Empty when it is about a member.</summary>
    public required string Title { get; init; }

    /// <summary>Whose action it was, or null. Kept as an ID so that their name is never copied.</summary>
    public Guid? ActorId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Whether it stays at the top of the list until something is done about it.</summary>
    public bool IsUrgent { get; set; }

    public bool IsSeen { get; init; }
}
