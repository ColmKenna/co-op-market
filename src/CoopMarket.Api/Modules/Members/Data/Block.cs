namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>A member who wants nothing more to do with another one. Unblocking deletes it.</summary>
internal sealed class Block
{
    public required Guid BlockerId { get; init; }

    /// <summary>The member they blocked, who is never told.</summary>
    public required Guid BlockedId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }
}
