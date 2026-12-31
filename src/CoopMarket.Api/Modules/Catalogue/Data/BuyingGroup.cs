namespace CoopMarket.Api.Modules.Catalogue.Data;

internal enum BuyingGroupStatus { Forming, Negotiating, Committed, Completed, Expired, Dissolved }

internal enum BuyingGroupAction { Pay, Confirm, Vote }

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
    public DateOnly Deadline { get; init; }
    public BuyingGroupStatus Status { get; set; }
    public List<BuyingGroupMember> Members { get; } = [];
}

internal sealed class BuyingGroupMember
{
    public Guid GroupId { get; init; }
    public BuyingGroup Group { get; init; } = null!;
    public Guid MemberId { get; init; }
    public List<Guid> PreferredProducts { get; set; } = [];
    public BuyingGroupAction? PendingAction { get; set; }
    public DateOnly? ActionDueOn { get; set; }
    public byte[] Version { get; init; } = [];
}
