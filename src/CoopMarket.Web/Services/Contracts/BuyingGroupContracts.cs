namespace CoopMarket.Web.Services;

public sealed record CreateGroupInput(string? Name, Guid? CategoryId, Guid? ProductId, int? TargetSize,
    string? Scope, DateOnly? Deadline, decimal? TargetPrice = null, int? Quantity = null);
public sealed record TriggerBulkRequestInput(bool Confirmed, decimal? TargetPrice = null);
public sealed record ReopenBulkRequestInput(int? ExtendDays = null, decimal? TargetPrice = null, bool ClearTargetPrice = false);
public sealed record GroupCreatedDto(Guid Id);
public sealed record BuyingGroupDto(Guid Id, string Name, string Focus, Guid CategoryId, Guid? ProductId,
    int TargetSize, int MemberCount, string Scope, DateOnly Deadline, string Status, bool IsOrganiser, bool IsMember,
    decimal? TargetPrice = null);
public sealed record BulkPurchaseRequestDto(Guid Id, int CombinedQuantity, int MemberCount, string Scope,
    decimal? TargetPrice, DateTimeOffset SentAtUtc, DateOnly ResponseDeadline, int Round, bool NoOffersPrompted,
    int TargetedSellerCount, int PendingSellerCount, int RespondedSellerCount, int DeclinedSellerCount,
    int NoResponseSellerCount);
public sealed record GroupPageDto(BuyingGroupDto[] Items, bool HasMore);
public sealed record GroupDetailsDto(BuyingGroupDto Group, bool Open, Guid[] PreferredProducts,
    string? PendingAction, DateOnly? ActionDueOn, GroupFeedDto? Feed = null,
    BulkPurchaseRequestDto? BulkRequest = null);
public sealed record GroupFeedDto(GroupPostDto[] Posts, long? OlderThan);
public sealed record GroupPostDto(string Text, DateTimeOffset SentAtUtc, bool IsSystem, bool IsOrganiser, GroupAuthorDto? Author);
public sealed record GroupAuthorDto(string FirstName, DateOnly MemberSince);
