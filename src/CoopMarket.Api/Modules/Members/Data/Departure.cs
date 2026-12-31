namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>
///     A member who is pausing or deleting their account. It outlives a deleted profile for a day, because an access
///     token does too.
/// </summary>
internal sealed class Departure
{
    /// <summary>The account's <c>sub</c> on the sign-in server.</summary>
    public required string AccountId { get; init; }

    public required Guid MemberId { get; init; }
    public required DateTimeOffset StartedAtUtc { get; set; }

    /// <summary>When nothing was left to finish with other members, or null while that is being checked. There is no way back after it for a deletion.</summary>
    public DateTimeOffset? ConfirmedAtUtc { get; init; }

    /// <summary>When a paused account is permanently deleted, or null for an immediate deletion.</summary>
    public DateTimeOffset? DeleteAtUtc { get; set; }

    /// <summary>When the pre-deletion warning email was sent for a paused account, or null.</summary>
    public DateTimeOffset? WarningSentAtUtc { get; set; }

    /// <summary>When to try the warning email again if it isn't known to be sent, or null before the first try.</summary>
    public DateTimeOffset? NextWarningAtUtc { get; init; }

    /// <summary>When everything was deleted, the account included, or null.</summary>
    public DateTimeOffset? FinishedAtUtc { get; init; }
}
