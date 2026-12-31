namespace CoopMarket.Web.Services;

public sealed record CreateGroupInput(string? Name, Guid? CategoryId, Guid? ProductId, int? TargetSize,
    string? Scope, DateOnly? Deadline);
public sealed record GroupCreatedDto(Guid Id);
public sealed record BuyingGroupDto(Guid Id, string Name, string Focus, Guid CategoryId, Guid? ProductId,
    int TargetSize, int MemberCount, string Scope, DateOnly Deadline, string Status, bool IsOrganiser, bool IsMember);
public sealed record GroupPageDto(BuyingGroupDto[] Items, bool HasMore);
public sealed record GroupDetailsDto(BuyingGroupDto Group, bool Open, Guid[] PreferredProducts,
    string? PendingAction, DateOnly? ActionDueOn, GroupFeedDto? Feed = null);
public sealed record GroupFeedDto(GroupPostDto[] Posts, long? OlderThan);
public sealed record GroupPostDto(string Text, DateTimeOffset SentAtUtc, bool IsSystem, bool IsOrganiser, GroupAuthorDto? Author);
public sealed record GroupAuthorDto(string FirstName, DateOnly MemberSince);
