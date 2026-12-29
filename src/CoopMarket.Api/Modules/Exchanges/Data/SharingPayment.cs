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

    /// <summary>The transfer of <see cref="NetCents" /> to the sharer's account at Stripe, or null while we still hold it.</summary>
    public string? TransferId { get; private set; }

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
