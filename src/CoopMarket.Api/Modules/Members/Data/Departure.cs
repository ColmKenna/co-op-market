namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>A member who is deleting their account. It outlives the profile for a day, because an access token does too.</summary>
internal sealed class Departure
{
    /// <summary>The account's <c>sub</c> on the sign-in server.</summary>
    public required string AccountId { get; init; }

    public required Guid MemberId { get; init; }
    public required DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>When nothing was left to finish with other members, or null while that is being checked. There is no way back after it.</summary>
    public DateTimeOffset? ConfirmedAtUtc { get; init; }

    /// <summary>When everything was deleted, the account included, or null.</summary>
    public DateTimeOffset? FinishedAtUtc { get; init; }
}
