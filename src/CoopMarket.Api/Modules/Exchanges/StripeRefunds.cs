using System.Globalization;
using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges;

internal enum RefundOutcome
{
    /// <summary>Stripe didn't answer clearly, so it may have happened.</summary>
    Unknown,

    /// <summary>Stripe accepted it, and the money is on its way.</summary>
    Pending,
    Succeeded,

    /// <summary>The seeker doesn't get the money.</summary>
    Failed,

    /// <summary>The sharer no longer has their part, so nothing was refunded.</summary>
    ShareGone
}

/// <param name="Outcome">What happened.</param>
/// <param name="Id">The refund at Stripe, if there is one.</param>
internal sealed record RefundResult(RefundOutcome Outcome, string? Id = null);

/// <summary>Gives seekers their money back.</summary>
internal interface IRefundProvider
{
    bool IsConfigured { get; }

    /// <summary>Takes money back from a sharer's account. Safe to repeat.</summary>
    /// <param name="transferId">The transfer that they got.</param>
    /// <param name="cents">How much of it they should have returned in all.</param>
    /// <param name="key">The same for every repeat of one try, and different for the next.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>Whether they returned that much. Null when Stripe didn't answer clearly.</returns>
    Task<bool?> TakeBackAsync(string transferId, int cents, string key, CancellationToken cancellationToken);

    /// <summary>Refunds part of a payment, unless that happened already.</summary>
    /// <param name="id">The refund.</param>
    /// <param name="cents">How much.</param>
    /// <param name="sessionId">The checkout session that it was paid in.</param>
    /// <param name="key">The same for every repeat of one try, and different for the next.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<RefundResult> RefundAsync(Guid id, int cents, string sessionId, string key, CancellationToken cancellationToken);

    /// <summary>Finds out what became of a refund.</summary>
    Task<RefundResult> ReadAsync(string stripeId, int cents, CancellationToken cancellationToken);
}

/// <summary>Refunds the seeker's card from our balance at Stripe. What the sharer got already is taken back first.</summary>
internal sealed class StripeRefunds(StripeApi stripe, ILogger<StripeRefunds> logger) : IRefundProvider
{
    public bool IsConfigured => stripe.IsConfigured;

    public async Task<bool?> TakeBackAsync(string transferId, int cents, string key, CancellationToken cancellationToken)
    {
        string path = $"v1/transfers/{Uri.EscapeDataString(transferId)}";
        using HttpRequestMessage read = StripeApi.Get(path);
        if ((await stripe.SendAsync<Transfer>(read, cancellationToken)).Body?.AmountReversed is not { } returned)
            return null;
        if (returned >= cents)
            return true;

        using HttpRequestMessage request = StripeApi.Post($"{path}/reversals", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["amount"] = (cents - returned).ToString(CultureInfo.InvariantCulture)
        }), $"sharing-reversal-{key}");
        StripeReply<Reversal> reply = await stripe.SendAsync<Reversal>(request, cancellationToken);
        return reply.Body is not null ? true : reply.WasRefused ? false : null;
    }

    public async Task<RefundResult> RefundAsync(
        Guid id, int cents, string sessionId, string key, CancellationToken cancellationToken)
    {
        if (await stripe.FindChargeAsync(sessionId, cancellationToken) is not { } charge)
            return new(RefundOutcome.Unknown);

        using HttpRequestMessage read = StripeApi.Get($"v1/refunds?limit=100&charge={Uri.EscapeDataString(charge)}");
        if ((await stripe.SendAsync<StripePage<Refund>>(read, cancellationToken)).Body?.Data is not { } earlier)
            return new(RefundOutcome.Unknown);
        // One that failed gave the money back to us, so it can be sent again.
        if (Array.Find(earlier, refund => refund.Metadata?.RefundId == id.ToString() && refund.Status is not ("failed" or "canceled")) is { } found)
            return Check(found, cents);

        using HttpRequestMessage request = StripeApi.Post("v1/refunds", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["charge"] = charge,
            ["amount"] = cents.ToString(CultureInfo.InvariantCulture),
            ["metadata[refund_id]"] = id.ToString()
        }), $"sharing-refund-{key}");
        StripeReply<Refund> reply = await stripe.SendAsync<Refund>(request, cancellationToken);
        return reply.Body is { } sent ? Check(sent, cents) : new(reply.WasRefused ? RefundOutcome.Failed : RefundOutcome.Unknown);
    }

    public async Task<RefundResult> ReadAsync(string stripeId, int cents, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = StripeApi.Get($"v1/refunds/{Uri.EscapeDataString(stripeId)}");
        return (await stripe.SendAsync<Refund>(request, cancellationToken)).Body is { } refund
            ? Check(refund, cents)
            : new(RefundOutcome.Unknown);
    }

    private RefundResult Check(Refund refund, int cents)
    {
        if (refund is not { Id: { Length: > 0 and <= 255 } id, Currency: "eur" } || refund.Amount != cents)
        {
            logger.LogError("The refund {StripeId} at Stripe isn't the one we asked for", refund.Id);
            return new(RefundOutcome.Unknown);
        }

        return new(refund.Status switch
        {
            "succeeded" => RefundOutcome.Succeeded,
            "pending" or "requires_action" => RefundOutcome.Pending,
            "failed" or "canceled" => RefundOutcome.Failed,
            _ => RefundOutcome.Unknown
        }, id);
    }

    private sealed record Transfer([property: JsonPropertyName("amount_reversed")] int? AmountReversed);

    private sealed record Reversal(string? Id);

    private sealed record Refund(string? Id, int? Amount, string? Currency, string? Status, RefundMetadata? Metadata);

    private sealed record RefundMetadata([property: JsonPropertyName("refund_id")] string? RefundId);
}
