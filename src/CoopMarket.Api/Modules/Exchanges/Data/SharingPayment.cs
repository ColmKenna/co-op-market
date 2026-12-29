namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>Part of the exchange row, so payment, handover and amended terms share a concurrency token.</summary>
internal sealed class SharingPayment
{
    public required int GrossCents { get; init; }
    public string? SessionId { get; set; }
    public DateTimeOffset? NextCheckAtUtc { get; set; }
    public DateTimeOffset? PaidAtUtc { get; private set; }
    public int? PlatformShareCents { get; private set; }
    public int? NetCents { get; private set; }

    /// <summary>How much goes back to the seeker in all, or null for nothing.</summary>
    public int? RefundCents { get; set; }

    /// <summary>What can still go back to the seeker.</summary>
    public int RefundableCents => PaidAtUtc is null ? 0 : GrossCents - (RefundCents ?? 0);

    /// <summary>What the sharer gets once refunds are taken off, or null until it is paid.</summary>
    public int? ShareCents => NetCents - (RefundCents ?? 0);

    /// <summary>The transfer of the sharer's part to their account at Stripe, or null while we still hold it.</summary>
    public string? TransferId { get; private set; }

    /// <summary>How much the last transfer was for, also when it isn't known whether it was sent.</summary>
    public int? TransferCents { get; set; }

    /// <summary>What the sharer got and has to give back, because of a refund after the transfer.</summary>
    public int OverpaidCents => TransferId is null ? 0 : TransferCents - ShareCents ?? 0;

    public DateTimeOffset? TransferredAtUtc { get; private set; }

    /// <summary>
    ///     When to try the transfer again, or null before the first try. It is saved before asking Stripe, so whenever it is
    ///     set the transfer may exist already.
    /// </summary>
    public DateTimeOffset? NextTransferAtUtc { get; set; }

    public void Complete(DateTimeOffset now)
    {
        PaidAtUtc = now;
        PlatformShareCents = 0;
        NetCents = GrossCents;
        NextCheckAtUtc = null;
    }

    public void PassOn(string transferId, DateTimeOffset now)
    {
        TransferId = transferId;
        TransferredAtUtc = now;
        NextTransferAtUtc = null;
    }
}
