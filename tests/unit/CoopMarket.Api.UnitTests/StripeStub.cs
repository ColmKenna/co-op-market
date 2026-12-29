using System.Net;
using System.Text;
using CoopMarket.Api.Modules.Exchanges;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CoopMarket.Api.UnitTests;

internal sealed record StripeCall(
    string Method, string Address, string Query, string? Authorization, string? Version, string? Key, string? Account,
    string? ContentType, string Body);

/// <summary>
///     Stands in for Stripe. Answers by address, or by method and address, and fails to connect when the status for one is null.
/// </summary>
internal sealed class StripeStub : HttpMessageHandler
{
    public Dictionary<string, string> Answers { get; } = [];
    public Dictionary<string, HttpStatusCode?> Statuses { get; } = [];
    public List<StripeCall> Calls { get; } = [];

    public StripeApi Open(string? key = "sk_test_1") => new(
        new HttpClient(this),
        new ConfigurationBuilder().AddInMemoryCollection([new("SharingPayments:StripeSecretKey", key)]).Build(),
        NullLogger<StripeApi>.Instance);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        Assert.Equal("https://api.stripe.com", uri.GetLeftPart(UriPartial.Authority));
        Calls.Add(new StripeCall(
            request.Method.Method, uri.AbsolutePath, uri.Query, request.Headers.Authorization?.ToString(),
            Header("Stripe-Version"), Header("Idempotency-Key"), Header("Stripe-Account"),
            request.Content?.Headers.ContentType?.ToString(),
            request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
        return (Statuses.TryGetValue($"{request.Method} {uri.AbsolutePath}", out HttpStatusCode? status) ||
                Statuses.TryGetValue(uri.AbsolutePath, out status)
            ? status
            : HttpStatusCode.OK) is { } answered
            ? new HttpResponseMessage(answered)
            {
                Content = new StringContent(
                    Answers.GetValueOrDefault($"{request.Method} {uri.AbsolutePath}") ?? Answers[uri.AbsolutePath], Encoding.UTF8,
                    "application/json")
            }
            : throw new HttpRequestException();

        string? Header(string name) =>
            request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.Single() : null;
    }
}
