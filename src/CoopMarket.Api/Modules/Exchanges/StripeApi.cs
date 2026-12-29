using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Polly;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Calls Stripe for payouts and refunds. It logs what went wrong, but not what a member typed.</summary>
internal sealed class StripeApi(HttpClient http, IConfiguration configuration, ILogger<StripeApi> logger)
{
    private const string Version = "2026-12-16.endive";

    private readonly string? _secret = StripeKey.Find(configuration);
    public bool IsConfigured => _secret is not null;

    public static HttpRequestMessage Get(string path) => new(HttpMethod.Get, "https://api.stripe.com/" + path);

    /// <param name="path">Where to.</param>
    /// <param name="content">What to send.</param>
    /// <param name="key">The same for every repeat of one try. Stripe then does it once.</param>
    public static HttpRequestMessage Post(string path, HttpContent content, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "https://api.stripe.com/" + path) { Content = content };
        request.Headers.Add("Idempotency-Key", key);
        return request;
    }

    /// <returns>The charge that a checkout session was paid with, or null when Stripe doesn't say so.</returns>
    public async Task<string?> FindChargeAsync(string sessionId, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = Get(
            $"v1/checkout/sessions/{Uri.EscapeDataString(sessionId)}?expand%5B%5D=payment_intent");
        return (await SendAsync<Session>(request, cancellationToken)).Body is
            { PaymentStatus: "paid", PaymentIntent.LatestCharge: { Length: > 0 } charge }
            ? charge
            : null;
    }

    public async Task<StripeReply<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken) where T : class
    {
        if (!IsConfigured)
            return new(null, null);

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secret);
        request.Headers.Add("Stripe-Version", Version);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new(response.StatusCode, await response.Content.ReadFromJsonAsync<T>(cancellationToken));

            logger.LogWarning(
                "Stripe answered {Status} ({Code}) to {Method} {Path}", (int)response.StatusCode,
                await ReadErrorCodeAsync(response, cancellationToken), request.Method, request.RequestUri!.AbsolutePath);
            return new(response.StatusCode, null);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(
                "Stripe can't be used for {Method} {Path} ({ErrorType})", request.Method, request.RequestUri!.AbsolutePath, error.GetType().Name);
            return new(null, null);
        }
    }

    /// <summary>Only the code, because the message can hold what a member typed.</summary>
    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<Failure>(cancellationToken))?.Error?.Code;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Failure(FailureDetail? Error);

    private sealed record FailureDetail(string? Code);

    private sealed record Session(
        [property: JsonPropertyName("payment_status")] string? PaymentStatus,
        [property: JsonPropertyName("payment_intent")] Intent? PaymentIntent);

    private sealed record Intent([property: JsonPropertyName("latest_charge")] string? LatestCharge);
}

/// <param name="Status">Null when there was no answer.</param>
/// <param name="Body">Null unless Stripe did what we asked.</param>
internal sealed record StripeReply<T>(HttpStatusCode? Status, T? Body) where T : class
{
    /// <summary>Whether Stripe did nothing. After a conflict, a time-out or an error of its own, it may have.</summary>
    public bool WasRefused =>
        Status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
            and not (HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests);
}

internal sealed record StripePage<T>(T[]? Data);
