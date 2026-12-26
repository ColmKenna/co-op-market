namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>A marketplace role that a member holds. Roles can be added later, never removed.</summary>
internal sealed class MemberRole
{
    public Guid MemberId { get; init; }
    public CommerceRole Role { get; init; }
    public bool IsDefault { get; set; }
    public required DateTimeOffset AddedAtUtc { get; init; }
}
