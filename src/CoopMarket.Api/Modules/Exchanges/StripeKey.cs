namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Turns payments and payouts on together. Only test keys count, because the site can't refund yet.</summary>
internal static class StripeKey
{
    public static string? Find(IConfiguration configuration) =>
        configuration["SharingPayments:StripeSecretKey"] is { } key && key.StartsWith("sk_test_", StringComparison.Ordinal) ? key : null;
}
