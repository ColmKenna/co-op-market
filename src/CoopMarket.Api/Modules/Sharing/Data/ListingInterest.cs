namespace CoopMarket.Api.Modules.Sharing.Data;

/// <summary>A member's request to be alerted when an on-loan item becomes available again.</summary>
internal sealed class ListingInterest
{
    public required Guid ListingId { get; init; }
    public required Guid MemberId { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
}
