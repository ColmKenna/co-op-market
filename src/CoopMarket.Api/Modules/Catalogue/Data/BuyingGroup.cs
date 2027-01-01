using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Catalogue.Data;

internal enum BuyingGroupStatus { Forming, Negotiating, Committed, Completed, Expired, Dissolved, Fulfilled }

internal enum BuyingGroupAction { Pay, Confirm, Vote }

internal enum BulkPurchaseTargetStatus { Pending, Responded, Declined, NoResponse }

internal enum CommitmentStatus { Pending, Confirmed, Excluded, Withdrawn }

internal enum ShortfallDecision { None, HonourLowerVolume, Renegotiate, Withdraw }

internal enum GroupOrderStatus { Placed, Processing, Dispatched, Delivered, Complete }

internal enum GroupPortionDisputeReason { Damaged, Incomplete, Missing }

internal sealed class BuyingGroup
{
    public const int NameLimit = 120;
    public Guid Id { get; init; }
    public Guid OrganiserId { get; init; }
    public required string Name { get; init; }
    public Guid CategoryId { get; init; }
    // Products may later be withdrawn. Keep the agreed focus even then.
    public Guid? ProductId { get; init; }
    public required string Focus { get; init; }
    public int TargetSize { get; init; }
    public required string Scope { get; init; }
    public decimal? TargetPrice { get; set; }
    public DateOnly Deadline { get; init; }
    public BuyingGroupStatus Status { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public DateTimeOffset? ArchivedAtUtc { get; set; }
    public List<BuyingGroupMember> Members { get; } = [];
}

internal sealed class BuyingGroupMessage
{
    public const int Limit = 2000;
    public long Id { get; init; }
    public Guid GroupId { get; init; }
    // Only lifecycle events have no author.
    public Guid? AuthorId { get; init; }
    public required string Text { get; init; }
    public DateTimeOffset SentAtUtc { get; init; }
}

internal sealed class BuyingGroupMember
{
    public Guid GroupId { get; init; }
    public BuyingGroup Group { get; init; } = null!;
    public Guid MemberId { get; init; }
    public int Quantity { get; set; } = 1;
    public List<Guid> PreferredProducts { get; set; } = [];
    public BuyingGroupAction? PendingAction { get; set; }
    public DateOnly? ActionDueOn { get; set; }
    public byte[] Version { get; init; } = [];
}

internal sealed class BulkPurchaseRequest
{
    public Guid Id { get; init; }
    public Guid GroupId { get; init; }
    public BuyingGroup Group { get; init; } = null!;
    public int CombinedQuantity { get; set; }
    public int MemberCount { get; set; }
    public required string Scope { get; init; }
    public decimal? TargetPrice { get; set; }
    public int Round { get; set; } = 1;
    public DateTimeOffset SentAtUtc { get; set; }
    public DateOnly ResponseDeadline { get; set; }
    public DateTimeOffset? DeadlineCheckedAtUtc { get; set; }
    public bool NoOffersPrompted { get; set; }
    public DateTimeOffset? VotingOpenedAtUtc { get; set; }
    public DateTimeOffset? VotingClosesAtUtc { get; set; }
    public bool IsSingleOfferReview { get; set; }
    public Guid? WinningOfferId { get; set; }
    public DateTimeOffset? VotingFinalisedAtUtc { get; set; }
    public DateTimeOffset? CommitmentOpensAtUtc { get; set; }
    public DateTimeOffset? CommitmentDeadlineUtc { get; set; }
    public DateTimeOffset? CommitmentFinalisedAtUtc { get; set; }
    public bool MoqShortfallDetected { get; set; }
    public ShortfallDecision SellerShortfallDecision { get; set; }
    public ShortfallDecision GroupShortfallDecision { get; set; }
    public List<BulkPurchaseRequestTarget> Targets { get; } = [];
    public List<SellerGroupOffer> Offers { get; } = [];
    public List<BuyingGroupOfferVote> Votes { get; } = [];
    public List<BuyingGroupCommitment> Commitments { get; } = [];
}

internal sealed class BulkPurchaseRequestTarget
{
    public Guid RequestId { get; init; }
    public BulkPurchaseRequest Request { get; init; } = null!;
    public Guid BusinessId { get; init; }
    public CommerceRole SellerRole { get; init; }
    public BulkPurchaseTargetStatus Status { get; set; } = BulkPurchaseTargetStatus.Pending;
    public string? DeclineReason { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

internal sealed class SellerGroupOffer
{
    public const int DeliveryTimelineLimit = 120;
    public const int NotesLimit = 1000;
    public const int DeclineReasonLimit = 500;

    public Guid Id { get; init; }
    public Guid RequestId { get; init; }
    public BulkPurchaseRequest Request { get; init; } = null!;
    public Guid GroupId { get; init; }
    public Guid BusinessId { get; init; }
    public CommerceRole SellerRole { get; init; }
    public decimal UnitPrice { get; set; }
    public int MinQuantity { get; set; }
    public int MaxQuantity { get; set; }
    public required string DeliveryTimeline { get; set; }
    public DateOnly ExpiryDate { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset SubmittedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public int Revision { get; set; } = 1;
    public bool IsWinningOffer { get; set; }
    public int FinalVoteCount { get; set; }
}

internal sealed class BuyingGroupOfferVote
{
    public Guid RequestId { get; init; }
    public BulkPurchaseRequest Request { get; init; } = null!;
    public Guid MemberId { get; init; }
    public Guid OfferId { get; set; }
    // Used in single-offer 48-hour accept/reject review; null for multi-offer votes.
    public bool? Accepted { get; set; }
    public DateTimeOffset CastAtUtc { get; set; }
}

internal sealed class BuyingGroupCommitment
{
    public const int NameLimit = 120;
    public const int PhoneLimit = 40;
    public const int LineLimit = 160;
    public const int PostcodeLimit = 20;
    public const int ReferenceLimit = 64;

    public Guid RequestId { get; init; }
    public BulkPurchaseRequest Request { get; init; } = null!;
    public Guid MemberId { get; init; }
    public CommitmentStatus Status { get; set; } = CommitmentStatus.Pending;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalAmount { get; set; }
    public string? RecipientName { get; set; }
    public string? Phone { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? Town { get; set; }
    public string? County { get; set; }
    public string? Postcode { get; set; }
    public string? PaymentInvoiceReference { get; set; }
    public DateTimeOffset? ConfirmedAtUtc { get; set; }
    public DateTimeOffset? ExcludedAtUtc { get; set; }
}

internal sealed class GroupOrder
{
    public const int TrackingLimit = 80;
    public const int DisputeWindowDays = 14;

    public Guid Id { get; init; }
    public Guid GroupId { get; init; }
    public BuyingGroup Group { get; init; } = null!;
    public Guid RequestId { get; init; }
    public BulkPurchaseRequest Request { get; init; } = null!;
    public Guid BusinessId { get; init; }
    public CommerceRole SellerRole { get; init; }
    public GroupOrderStatus Status { get; set; } = GroupOrderStatus.Placed;
    public int TotalQuantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalAmount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? ProcessingAtUtc { get; set; }
    public DateTimeOffset? DispatchedAtUtc { get; set; }
    public DateTimeOffset? DeliveredAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateOnly? DisputeWindowEndsOn { get; set; }
    public List<GroupOrderManifest> Manifests { get; } = [];
}

internal sealed class GroupOrderManifest
{
    public const int DisputeNotesLimit = 1000;

    public Guid Id { get; init; }
    public Guid GroupOrderId { get; init; }
    public GroupOrder GroupOrder { get; init; } = null!;
    public Guid MemberId { get; init; }
    public int Quantity { get; init; }
    public decimal TotalAmount { get; init; }
    public required string RecipientName { get; init; }
    public required string Phone { get; init; }
    public required string AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public required string Town { get; init; }
    public required string County { get; init; }
    public string? Postcode { get; init; }
    public string? PaymentInvoiceReference { get; set; }
    public DateOnly? EstimatedDeliveryDate { get; set; }
    public string? TrackingReference { get; set; }
    public DateTimeOffset? DispatchedAtUtc { get; set; }
    public DateTimeOffset? ReceiptConfirmedAtUtc { get; set; }
    public GroupPortionDisputeReason? DisputeReason { get; set; }
    public string? DisputeNotes { get; set; }
    public DateTimeOffset? DisputedAtUtc { get; set; }
    public Guid? OrderId { get; set; }
    public int? InvoiceNumber { get; set; }
}

internal sealed class DismissedGroupSuggestion
{
    public Guid MemberId { get; init; }
    public Guid GroupId { get; init; }
    public BuyingGroup Group { get; init; } = null!;
    public DateTimeOffset DismissedAtUtc { get; init; }
}
