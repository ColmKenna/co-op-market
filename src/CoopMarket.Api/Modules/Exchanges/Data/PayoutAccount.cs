using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>Whether a member can get the money that others pay them. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PayoutStatus>))]
public enum PayoutStatus
{
    /// <summary>The member never started. Never stored, because they have no account then.</summary>
    NotStarted = 0,

    /// <summary>Stripe still needs something from the member.</summary>
    Unfinished = 1,

    /// <summary>Stripe is checking what the member sent.</summary>
    Checking = 2,

    /// <summary>Money can go to the member's bank account.</summary>
    Ready = 3,

    /// <summary>Stripe doesn't pay this member. Only Stripe can change that.</summary>
    Refused = 4
}

/// <summary>A member's account at Stripe, which checks who they are and pays into their bank account. Their bank details are only there.</summary>
internal sealed class PayoutAccount
{
    /// <summary>How long to keep asking Stripe about an account after it was last used.</summary>
    public static readonly TimeSpan WatchDuration = TimeSpan.FromDays(30);

    public required Guid MemberId { get; init; }

    /// <summary>Its ID at Stripe.</summary>
    public required string AccountId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }
    public PayoutStatus Status { get; set; } = PayoutStatus.Unfinished;

    /// <summary>The last payment into their bank account, if it failed. Null once a later one didn't.</summary>
    public string? FailedPayoutId { get; private set; }

    /// <summary>When we found out about <see cref="FailedPayoutId" />.</summary>
    public DateTimeOffset? FailedAtUtc { get; private set; }

    /// <summary>When to ask Stripe about it next, or null while nothing is going on.</summary>
    public DateTimeOffset? NextCheckAtUtc { get; set; }

    /// <summary>Until when something may still change without the member coming back here.</summary>
    public DateTimeOffset WatchUntilUtc { get; private set; }

    /// <summary>Whether the member left, so that the account must be closed once it is empty.</summary>
    public bool MustClose { get; set; }

    public byte[] Version { get; init; } = [];

    /// <summary>Starts watching the account, because the member went to Stripe or money went to it.</summary>
    public void Watch(DateTimeOffset now)
    {
        WatchUntilUtc = now + WatchDuration;
        ScheduleCheck(now);
    }

    public void ScheduleCheck(DateTimeOffset now) =>
        NextCheckAtUtc = now < WatchUntilUtc ? now.AddHours(Status == PayoutStatus.Ready ? 6 : 1) : null;

    /// <summary>Records what Stripe says.</summary>
    /// <param name="status">How the account stands.</param>
    /// <param name="latest">The last payment into the member's bank account, or null when none is known.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether something went wrong that the member doesn't know of yet.</returns>
    public bool Update(PayoutStatus status, BankPayout? latest, DateTimeOffset now)
    {
        bool isNewFailure = latest is { HasFailed: true } && latest.Id != FailedPayoutId;
        // A failed payment also stops the account until the bank details are right. That is one problem, not two.
        bool hasStopped = Status is PayoutStatus.Ready or PayoutStatus.Checking &&
                          status is PayoutStatus.Unfinished or PayoutStatus.Refused && FailedAtUtc is null;
        Status = status;
        if (isNewFailure)
        {
            FailedPayoutId = latest!.Id;
            FailedAtUtc = now;
        }
        else if (latest is { HasFailed: false })
        {
            FailedPayoutId = null;
            FailedAtUtc = null;
        }

        return isNewFailure || hasStopped;
    }
}

/// <summary>A payment from Stripe into a member's bank account.</summary>
internal sealed record BankPayout(string Id, bool HasFailed);
