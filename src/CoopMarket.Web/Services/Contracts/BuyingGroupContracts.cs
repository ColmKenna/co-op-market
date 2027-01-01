namespace CoopMarket.Web.Services;

public sealed record CreateGroupInput(string? Name, Guid? CategoryId, Guid? ProductId, int? TargetSize,
    string? Scope, DateOnly? Deadline, decimal? TargetPrice = null, int? Quantity = null);
public sealed record TriggerBulkRequestInput(bool Confirmed, decimal? TargetPrice = null);
public sealed record ReopenBulkRequestInput(int? ExtendDays = null, decimal? TargetPrice = null, bool ClearTargetPrice = false);
public sealed record GroupCreatedDto(Guid Id);
public sealed record BuyingGroupDto(Guid Id, string Name, string Focus, Guid CategoryId, Guid? ProductId,
    int TargetSize, int MemberCount, string Scope, DateOnly Deadline, string Status, bool IsOrganiser, bool IsMember,
    decimal? TargetPrice = null, bool IsArchived = false, DateTimeOffset? ArchivedAtUtc = null,
    string? MatchReason = null);
public sealed record BulkPurchaseRequestDto(Guid Id, int CombinedQuantity, int MemberCount, string Scope,
    decimal? TargetPrice, DateTimeOffset SentAtUtc, DateOnly ResponseDeadline, int Round, bool NoOffersPrompted,
    int TargetedSellerCount, int PendingSellerCount, int RespondedSellerCount, int DeclinedSellerCount,
    int NoResponseSellerCount);
public sealed record GroupPageDto(BuyingGroupDto[] Items, bool HasMore);
public sealed record GroupDetailsDto(BuyingGroupDto Group, bool Open, Guid[] PreferredProducts,
    string? PendingAction, DateOnly? ActionDueOn, GroupFeedDto? Feed = null,
    BulkPurchaseRequestDto? BulkRequest = null, GroupOfferDto[]? Offers = null,
    bool InvitationActive = true, string? SupportEmail = null,
    GroupVotingDto? Voting = null, GroupCommitmentDto? Commitment = null,
    MemberGroupOrderDto? GroupOrder = null);
public sealed record GroupFeedDto(GroupPostDto[] Posts, long? OlderThan);
public sealed record GroupPostDto(string Text, DateTimeOffset SentAtUtc, bool IsSystem, bool IsOrganiser, GroupAuthorDto? Author);
public sealed record GroupAuthorDto(string FirstName, DateOnly MemberSince);

public sealed record SellerOfferDto(Guid Id, decimal UnitPrice, int MinQuantity, int MaxQuantity,
    string DeliveryTimeline, DateOnly ExpiryDate, string? Notes, int Revision,
    DateTimeOffset SubmittedAtUtc, DateTimeOffset UpdatedAtUtc);
public sealed record GroupOfferDto(Guid Id, Guid BusinessId, string SellerName, CommerceRole SellerRole,
    decimal UnitPrice, int MinQuantity, int MaxQuantity, string DeliveryTimeline, DateOnly ExpiryDate,
    string? Notes, int Revision, DateTimeOffset UpdatedAtUtc, bool? MeetsTargetPrice,
    decimal? SellerRating = null, int SellerRatingCount = 0, decimal? EstimatedIndividualCost = null,
    int? VoteCount = null, bool IsWinningOffer = false);
public sealed record GroupVotingDto(bool VotingOpen, bool IsSingleOfferReview, DateTimeOffset? VotingClosesAtUtc,
    Guid? WinningOfferId, Guid? MyVoteOfferId, bool? MyVoteAccepted, string TieBreakerRule, bool CanOpenVotingEarly);
public sealed record VoteOfferInput(Guid OfferId, bool? Accept = null);
public sealed record SellerGroupRequestDto(Guid RequestId, Guid GroupId, string GroupName, string Focus,
    Guid CategoryId, Guid? ProductId, int CombinedQuantity, int MemberCount, string Scope,
    decimal? TargetPrice, DateOnly ResponseDeadline, DateTimeOffset SentAtUtc, string Status,
    int CurrentInventory, bool CanRespond, SellerOfferDto? Offer,
    bool MoqShortfallDetected = false, int CommittedQuantity = 0,
    string SellerShortfallDecision = "None", string GroupShortfallDecision = "None");
public sealed record SellerGroupRequestPageDto(SellerGroupRequestDto[] Items);
public sealed record SubmitGroupOfferInput(decimal UnitPrice, int MinQuantity, int MaxQuantity,
    string? DeliveryTimeline, DateOnly? ExpiryDate, string? Notes = null);
public sealed record DeclineGroupRequestInput(string? Reason = null);
public sealed record ConfirmCommitmentInput(int Quantity, string? RecipientName, string? Phone,
    string? Line1, string? Line2, string? Town, string? County, string? Postcode);
public sealed record ShortfallDecisionInput(string Decision);
public sealed record GroupCommitmentDto(string Status, int Quantity, decimal UnitPrice, decimal TotalAmount,
    int OfferMinQuantity, int OfferMaxQuantity, int CommittedTotalQuantity, int ConfirmedCount,
    int PendingCount, int ExcludedCount, DateTimeOffset? DeadlineUtc, bool WindowOpen,
    bool MoqShortfallDetected, string SellerShortfallDecision, string GroupShortfallDecision,
    string? RecipientName, string? Phone, string? AddressLine1, string? AddressLine2,
    string? Town, string? County, string? Postcode, string? PaymentInvoiceReference,
    DateTimeOffset? ConfirmedAtUtc);

public sealed record MemberGroupOrderDto(Guid Id, string Status, int Quantity, decimal UnitPrice, decimal TotalAmount,
    string? PaymentInvoiceReference, DateOnly? EstimatedDeliveryDate, string? TrackingReference,
    DateTimeOffset? DispatchedAtUtc, DateTimeOffset? DeliveredAtUtc, DateTimeOffset? CompletedAtUtc,
    DateTimeOffset? ReceiptConfirmedAtUtc, DateOnly? DisputeWindowEndsOn, bool CanConfirmReceipt,
    bool CanRaiseDispute, string? DisputeReason, string? DisputeNotes, DateTimeOffset? DisputedAtUtc,
    Guid? OrderId = null, int? InvoiceNumber = null);

public sealed record GroupOrderManifestDto(Guid Id, Guid MemberId, int Quantity, decimal TotalAmount,
    string RecipientName, string Phone, string AddressLine1, string? AddressLine2, string Town,
    string County, string? Postcode, string? PaymentInvoiceReference, DateOnly? EstimatedDeliveryDate,
    string? TrackingReference, DateTimeOffset? DispatchedAtUtc, DateTimeOffset? ReceiptConfirmedAtUtc,
    string? DisputeReason, string? DisputeNotes, DateTimeOffset? DisputedAtUtc,
    Guid? OrderId = null, int? InvoiceNumber = null);

public sealed record SellerGroupOrderDto(Guid Id, Guid GroupId, string GroupName, string Status,
    int TotalQuantity, decimal UnitPrice, decimal TotalAmount, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ProcessingAtUtc, DateTimeOffset? DispatchedAtUtc, DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? CompletedAtUtc, DateOnly? DisputeWindowEndsOn, GroupOrderManifestDto[] Manifests);

public sealed record SellerGroupOrderPageDto(SellerGroupOrderDto[] Items);

public sealed record UpdateGroupOrderStatusInput(
    string Status, Guid? ManifestId = null, DateOnly? EstimatedDeliveryDate = null, string? TrackingReference = null);

public sealed record RaiseGroupOrderDisputeInput(string Reason, string Notes);
