namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Turns payments, payouts and refunds on together. Only test keys count, until somebody decides to take real money.</summary>
internal static class StripeKey
{
    public static string? Find(IConfiguration configuration) =>
        configuration["SharingPayments:StripeSecretKey"] is { } key && key.StartsWith("sk_test_", StringComparison.Ordinal) ? key : null;
}
