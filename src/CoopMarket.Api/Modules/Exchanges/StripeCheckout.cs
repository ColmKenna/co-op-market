using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoopMarket.Api.Email;
using Microsoft.Extensions.Options;
using Polly;

namespace CoopMarket.Api.Modules.Exchanges;

internal enum CheckoutStatus
{
    Open,
    Paid,
    Expired
}

internal sealed record CheckoutSession(string Id, CheckoutStatus Status, string? Url);

internal interface ISharingCheckout
{
    bool IsConfigured { get; }
    Task<CheckoutSession?> CreateAsync(Guid exchangeId, int cents, string key, CancellationToken cancellationToken);
    Task<CheckoutSession?> ReadAsync(Guid exchangeId, int cents, string sessionId, bool expire, CancellationToken cancellationToken);
}

/// <summary>Card entry stays on Stripe. Only a matching session retrieved using the API secret can prove payment.</summary>
internal sealed class StripeCheckout(
    HttpClient http, IConfiguration configuration, IOptions<ApiEmailOptions> site, ILogger<StripeCheckout> logger) : ISharingCheckout
{
    private readonly string? _secret = StripeKey.Find(configuration);
    public bool IsConfigured => _secret is not null;

    public async Task<CheckoutSession?> CreateAsync(Guid exchangeId, int cents, string key, CancellationToken cancellationToken)
    {
        string back = $"{site.Value.WebsiteUrl.TrimEnd('/')}/requests/{exchangeId}";
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.stripe.com/v1/checkout/sessions");
        request.Headers.Add("Idempotency-Key", key);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["mode"] = "payment",
            ["payment_method_types[0]"] = "card",
            ["client_reference_id"] = exchangeId.ToString(),
            ["line_items[0][price_data][currency]"] = "eur",
            ["line_items[0][price_data][unit_amount]"] = cents.ToString(CultureInfo.InvariantCulture),
            ["line_items[0][price_data][product_data][name]"] = "Community sharing exchange",
            ["line_items[0][quantity]"] = "1",
            ["success_url"] = $"{back}?handler=Payment",
            ["cancel_url"] = back
        });
        return await SendAsync(request, exchangeId, cents, null, cancellationToken);
    }

    public async Task<CheckoutSession?> ReadAsync(
        Guid exchangeId, int cents, string sessionId, bool expire, CancellationToken cancellationToken)
    {
        string url = $"https://api.stripe.com/v1/checkout/sessions/{Uri.EscapeDataString(sessionId)}";
        using var request = expire
            ? new HttpRequestMessage(HttpMethod.Post, url + "/expire")
            : new HttpRequestMessage(HttpMethod.Get, url);
        return await SendAsync(request, exchangeId, cents, sessionId, cancellationToken);
    }

    private async Task<CheckoutSession?> SendAsync(
        HttpRequestMessage request, Guid exchangeId, int cents, string? expectedId, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            return null;

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secret);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            Session? session = await response.Content.ReadFromJsonAsync<Session>(cancellationToken);
            if (session is not { Mode: "payment", Currency: "eur", Livemode: false, Id.Length: > 0 and <= 255 } ||
                session.AmountTotal != cents || session.ClientReferenceId != exchangeId.ToString() ||
                (expectedId is not null && session.Id != expectedId))
                return null;

            return session switch
            {
                { Status: "complete", PaymentStatus: "paid" } when expectedId is not null => new(session.Id, CheckoutStatus.Paid, null),
                { Status: "expired", PaymentStatus: "unpaid" } => new(session.Id, CheckoutStatus.Expired, null),
                { Status: "open", PaymentStatus: "unpaid" } when
                    Uri.TryCreate(session.Url, UriKind.Absolute, out Uri? uri) &&
                    uri is { Scheme: "https", Host: "checkout.stripe.com", IsDefaultPort: true, UserInfo: "" }
                    => new(session.Id, CheckoutStatus.Open, session.Url),
                _ => null
            };
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Sharing checkout unavailable for {ExchangeId} ({ErrorType})", exchangeId, error.GetType().Name);
            return null;
        }
    }

    private sealed record Session(
        string? Id, string? Status, string? Mode, string? Currency, string? Url, bool? Livemode,
        [property: JsonPropertyName("amount_total")] int? AmountTotal,
        [property: JsonPropertyName("client_reference_id")] string? ClientReferenceId,
        [property: JsonPropertyName("payment_status")] string? PaymentStatus);
}
