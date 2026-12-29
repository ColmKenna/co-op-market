using System.Net;
using System.Text;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Exchanges;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.UnitTests;

public sealed class StripeCheckoutTests
{
    private static readonly Guid ExchangeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private const string Open =
        """{"id":"cs_test_1","status":"open","payment_status":"unpaid","mode":"payment","currency":"eur","livemode":false,"amount_total":1250,"client_reference_id":"33333333-3333-3333-3333-333333333333","url":"https://checkout.stripe.com/c/pay/cs_test_1"}""";

    private static readonly string Paid = Open.Replace("\"open\"", "\"complete\"").Replace("\"unpaid\"", "\"paid\"");

    [Fact]
    public async Task Should_AskStripeForTheAgreedAmount_And_ReturnItsPage()
    {
        using var stripe = new Stripe(HttpStatusCode.OK, Open);
        CheckoutSession? session = await Create(stripe).CreateAsync(ExchangeId, 1250, "key-1", CancellationToken.None);

        Assert.Equal(new CheckoutSession("cs_test_1", "open", "https://checkout.stripe.com/c/pay/cs_test_1"), session);
        Assert.Equal("POST https://api.stripe.com/v1/checkout/sessions", stripe.Address);
        Assert.Equal(("Bearer sk_test_1", "key-1"), (stripe.Authorization, stripe.IdempotencyKey));
        Assert.Contains("unit_amount]=1250&", stripe.Body);
        Assert.Contains("[currency]=eur&", stripe.Body);
        Assert.Contains($"success_url=https://market.example/requests/{ExchangeId}?handler=Payment&", stripe.Body);
        Assert.EndsWith($"cancel_url=https://market.example/requests/{ExchangeId}", stripe.Body);
    }

    [Theory]
    [InlineData(false, "GET https://api.stripe.com/v1/checkout/sessions/cs_test_1")]
    [InlineData(true, "POST https://api.stripe.com/v1/checkout/sessions/cs_test_1/expire")]
    public async Task Should_ReadOrExpireTheSession(bool expire, string address)
    {
        using var stripe = new Stripe(HttpStatusCode.OK, Open.Replace("\"open\"", "\"expired\""));
        CheckoutSession? session = await Create(stripe).ReadAsync(ExchangeId, 1250, "cs_test_1", expire, CancellationToken.None);

        Assert.Equal(new CheckoutSession("cs_test_1", "expired", null), session);
        Assert.Equal(address, stripe.Address);
    }

    [Fact]
    public async Task Should_AcceptAMatchingPayment()
    {
        using var stripe = new Stripe(HttpStatusCode.OK, Paid);
        Assert.Equal(new CheckoutSession("cs_test_1", "paid", null), await ReadAsync(stripe));
    }

    [Theory]
    [InlineData("\"amount_total\":1250", "\"amount_total\":1")]
    [InlineData("\"currency\":\"eur\"", "\"currency\":\"huf\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"mode\":\"payment\"", "\"mode\":\"setup\"")]
    [InlineData("\"id\":\"cs_test_1\"", "\"id\":\"cs_test_2\"")]
    [InlineData("\"client_reference_id\":\"33333333", "\"client_reference_id\":\"44444444")]
    [InlineData("\"payment_status\":\"paid\"", "\"payment_status\":\"unpaid\"")]
    [InlineData("{", "")]
    public async Task Should_NotTakeAnythingElseForAPayment(string part, string changed)
    {
        Assert.Contains(part, Paid);
        using var stripe = new Stripe(HttpStatusCode.OK, Paid.Replace(part, changed));
        Assert.Null(await ReadAsync(stripe));
    }

    [Theory]
    [InlineData("https://checkout.stripe.com.example/c/pay")]
    [InlineData("https://user@checkout.stripe.com/c/pay")]
    [InlineData("http://checkout.stripe.com/c/pay")]
    public async Task Should_NotSendAnyoneToAnotherSite(string url)
    {
        using var stripe = new Stripe(HttpStatusCode.OK, Open.Replace("https://checkout.stripe.com/c/pay/cs_test_1", url));
        Assert.Null(await ReadAsync(stripe));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task Should_KnowNothing_When_StripeRefusesOrIsDown(HttpStatusCode? status)
    {
        using var stripe = new Stripe(status, "{}");
        Assert.Null(await ReadAsync(stripe));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sk_live_1")]
    public async Task Should_StayOff_Without_ATestKey(string? key)
    {
        using var stripe = new Stripe(HttpStatusCode.OK, Open);
        StripeCheckout checkout = Create(stripe, key);

        Assert.False(checkout.IsConfigured);
        Assert.Null(await checkout.CreateAsync(ExchangeId, 1250, "key-1", CancellationToken.None));
        Assert.Null(stripe.Address);
    }

    [Theory]
    [InlineData("12.50", 1250)]
    [InlineData(" 0.5 ", 50)]
    [InlineData("999999.99", 99999999)]
    [InlineData("0.49", null)]
    [InlineData("1000000", null)]
    [InlineData("12.505", null)]
    [InlineData("12,50", null)]
    [InlineData("-5", null)]
    [InlineData("€5", null)]
    public void Should_ReadAnAmountInEuro(string input, int? cents) =>
        Assert.Equal(cents, ConversationEndpoints.ParseAmount(input));

    private static Task<CheckoutSession?> ReadAsync(Stripe stripe) =>
        Create(stripe).ReadAsync(ExchangeId, 1250, "cs_test_1", expire: false, CancellationToken.None);

    private static StripeCheckout Create(Stripe stripe, string? key = "sk_test_1") => new(
        new HttpClient(stripe),
        new ConfigurationBuilder().AddInMemoryCollection([new("SharingPayments:StripeSecretKey", key)]).Build(),
        Options.Create(new ApiEmailOptions { WebsiteUrl = "https://market.example/" }),
        NullLogger<StripeCheckout>.Instance);

    /// <summary>Gives every call the same answer, or fails to connect when there is no status.</summary>
    private sealed class Stripe(HttpStatusCode? status, string json) : HttpMessageHandler
    {
        public string? Address { get; private set; }
        public string? Authorization { get; private set; }
        public string? IdempotencyKey { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Address = $"{request.Method} {request.RequestUri}";
            Authorization = request.Headers.Authorization?.ToString();
            IdempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out IEnumerable<string>? keys) ? keys.Single() : null;
            if (request.Content is not null)
                Body = WebUtility.UrlDecode(await request.Content.ReadAsStringAsync(cancellationToken));
            return status is null
                ? throw new HttpRequestException()
                : new HttpResponseMessage(status.Value) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
