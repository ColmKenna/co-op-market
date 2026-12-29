using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>How a refund stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RefundStatus>))]
internal enum RefundStatus
{
    /// <summary>Stripe hasn't confirmed it yet.</summary>
    Started,

    Refunded,

    /// <summary>It waits for a moderator.</summary>
    Failed,

    /// <summary>It failed, and a moderator dealt with it outside Stripe.</summary>
    Settled
}

/// <summary>Money of a payment that goes back to the seeker.</summary>
internal sealed class SharingRefund
{
    /// <summary>How long to watch a refund. Stripe can still say that a bank sent it back.</summary>
    private static readonly TimeSpan WatchTime = TimeSpan.FromDays(30);

    /// <summary>The cancelled exchange's, or the claim's when a moderator decided so. So neither gives money back twice.</summary>
    public required Guid Id { get; init; }

    public required Guid ExchangeId { get; init; }
    public Exchange Exchange { get; init; } = null!;
    public required int Cents { get; init; }
    public required DateTimeOffset AskedAtUtc { get; init; }

    /// <summary>The refund at Stripe, or null until it accepted one.</summary>
    public string? StripeId { get; private set; }

    public DateTimeOffset? RefundedAtUtc { get; private set; }
    public DateTimeOffset? FailedAtUtc { get; private set; }

    /// <summary>Whether it failed because Stripe couldn't take the sharer's part back from them.</summary>
    public bool IsShareGone { get; private set; }

    /// <summary>When a moderator said that it was dealt with another way, or null.</summary>
    public DateTimeOffset? SettledAtUtc { get; private set; }

    /// <summary>The moderator's account. Only for the staff.</summary>
    public string? SettledBy { get; private set; }

    /// <summary>When to go on with it, or null when nothing is left to do or a moderator has to step in.</summary>
    public DateTimeOffset? NextStepAtUtc { get; set; }

    public byte[] Version { get; init; } = [];

    public RefundStatus Status =>
        SettledAtUtc is not null ? RefundStatus.Settled :
        FailedAtUtc is not null ? RefundStatus.Failed :
        RefundedAtUtc is not null ? RefundStatus.Refunded : RefundStatus.Started;

    /// <summary>Records what Stripe says about it.</summary>
    /// <returns>Whether Stripe accepted it just now.</returns>
    public bool Record(RefundResult result, DateTimeOffset now)
    {
        bool isNew = StripeId is null;
        switch (result.Outcome)
        {
            case RefundOutcome.Pending:
                StripeId = result.Id;
                RefundedAtUtc = null;
                NextStepAtUtc = now.AddHours(1);
                return isNew;
            case RefundOutcome.Succeeded:
                StripeId = result.Id;
                RefundedAtUtc ??= now;
                NextStepAtUtc = now < RefundedAtUtc + WatchTime ? now.AddDays(1) : null;
                return isNew;
            case RefundOutcome.Failed or RefundOutcome.ShareGone:
                RefundedAtUtc = null;
                FailedAtUtc = now;
                IsShareGone = result.Outcome == RefundOutcome.ShareGone;
                NextStepAtUtc = null;
                return false;
            default:
                return false;
        }
    }

    /// <summary>Starts again after it failed.</summary>
    /// <returns>Whether a moderator could do so.</returns>
    public bool Retry(DateTimeOffset now)
    {
        if (Status != RefundStatus.Failed)
            return false;

        StripeId = null;
        FailedAtUtc = null;
        NextStepAtUtc = now;
        return true;
    }

    /// <summary>Records that it was dealt with another way after it failed.</summary>
    /// <returns>Whether a moderator could do so.</returns>
    public bool Settle(string accountId, DateTimeOffset now)
    {
        if (Status != RefundStatus.Failed)
            return false;

        SettledAtUtc = now;
        SettledBy = accountId;
        return true;
    }
}
