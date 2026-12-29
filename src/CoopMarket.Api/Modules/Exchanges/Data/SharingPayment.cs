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

    public void Complete(DateTimeOffset now)
    {
        PaidAtUtc = now;
        PlatformShareCents = 0;
        NetCents = GrossCents;
        NextCheckAtUtc = null;
    }
}
