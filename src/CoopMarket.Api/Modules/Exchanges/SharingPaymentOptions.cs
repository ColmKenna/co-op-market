namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>How the platform earns from what members pay each other.</summary>
internal sealed class SharingPaymentOptions
{
    public const int MaxCommissionPercent = 50;

    /// <summary>How many percent of the money in new terms the platform keeps, such as 2.5. Zero turns it off.</summary>
    public decimal CommissionPercent { get; set; }

    /// <returns>The platform's part of an amount, rounded down to a cent.</returns>
    public int CommissionOf(int cents) => (int)(cents * CommissionPercent / 100);
}
