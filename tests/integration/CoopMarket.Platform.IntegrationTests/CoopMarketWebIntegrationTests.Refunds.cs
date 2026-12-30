using System.Net;
using System.Text.RegularExpressions;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>What members and moderators see of refunds.</summary>
public sealed partial class CoopMarketWebIntegrationTests
{
    private const string RefundsPath = "/moderation/refunds";
    private const string RefundsAddress = "/api/v1/moderation/refunds";
    private const string RefundId = "12121212-1212-1212-1212-121212121212";
    private const string BankDelay = "Your bank can take 5 to 10 working days to show it.";

    [Theory]
    [InlineData("Started", "€500.00 is being refunded.", true)]
    [InlineData("Refunded", "€500.00 was refunded on 2 July at 11:00.", true)]
    [InlineData("Failed", "The refund of €500.00 didn't go through. A moderator will sort it out.", false)]
    [InlineData("Settled", "Stripe couldn't refund €500.00, so a moderator settled it another way.", false)]
    public async Task Should_SayHowARefundStands(string status, string text, bool isOnItsWay)
    {
        string payment = WithRefund(Paid, status).Replace("\"netCents\":125000", "\"netCents\":75000");
        using StubApi seeker = PaidExchangeApi(isYours: true, payment, status: "Completed");
        string html = await GetPaymentPageAsync(seeker);
        Assert.Contains(text, html);
        Assert.Equal(isOnItsWay, html.Contains(BankDelay));

        using StubApi sharer = PaidExchangeApi(isYours: false, payment, status: "Completed");
        html = await GetPaymentPageAsync(sharer);
        Assert.Contains(text, html);
        Assert.Contains("Your share is €750.00.", html);
        Assert.DoesNotContain(BankDelay, html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_PromiseTheSharerNothing_When_ItWasCancelled(bool isYours)
    {
        string payment = WithRefund(Paid, "Started").Replace("\"netCents\":125000", "\"netCents\":0");
        using StubApi api = PaidExchangeApi(isYours, payment, status: "Cancelled");
        string html = await GetPaymentPageAsync(api);

        Assert.Contains("is being refunded.", html);
        Assert.DoesNotContain("Your share", html);
        Assert.DoesNotContain("gets it once", html);
    }

    [Fact]
    public async Task Should_LetAModeratorRefundWhatWasPaid()
    {
        using var api = new StubApi(HttpStatusCode.OK, WithPayment(WithRefund(Paid, "Refunded")))
        {
            Respond = request => request.Method == HttpMethod.Post
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson("refund", "Enter an amount such as 12.50."))
                : null
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, MidExchange());
        using HttpClient client = CreateClient(factory, "mod|api");
        string html = WebUtility.HtmlDecode(await client.GetStringAsync("/moderation" + ClaimPath));

        Assert.Contains("€1,250.00 on 2 July at 00:30", html);
        Assert.Contains("€500.00 was refunded on 2 July at 11:00.", html);
        Assert.Contains("How much does Bobby get back, in euro? (optional)", html);
        Assert.Contains("Up to €750.00. It goes back to their card, and Ally gets that much less.", html);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(html), ["steps"] = "1", ["decision"] = "OwnerAtFault", ["reason"] = "Old crack",
            ["refund"] = "900"
        });
        using HttpResponseMessage response = await client.PostAsync($"/moderation{ClaimPath}?handler=Decide", form);
        Assert.Contains(api.Requests, request => request.StartsWith("POST", StringComparison.Ordinal) && request.Contains("\"refund\":\"900\""));
        string refund = FindControlTag(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()), "refund");
        Assert.Contains("value=\"900\"", refund);
        Assert.Contains("aria-invalid=\"true\"", refund);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Unpaid)]
    public async Task Should_OfferModeratorsNoRefund_When_NothingWasPaid(string? payment)
    {
        using var api = new StubApi(HttpStatusCode.OK, payment is null ? ClaimCase : WithPayment(payment));
        (_, string html) = await GetAsync(
            api, "/moderation" + ClaimPath, "mod|api", clock: new FakeTimeProvider(new DateTimeOffset(2026, 7, 9, 10, 0, 0, TimeSpan.Zero)));

        Assert.Contains(">Close the claim</summary>", html);
        Assert.DoesNotContain("id=\"refund\"", html);
        Assert.Contains("make anyone pay.</p>", html);
    }

    [Theory]
    [InlineData(true, "Stripe couldn't take it back from Ally. It has probably gone to their bank already.")]
    [InlineData(false, "Stripe couldn't send it back to their card.")]
    public async Task Should_ShowModeratorsWhyARefundFailed(bool isShareGone, string reason)
    {
        using StubApi api = FailedRefundsApi(isShareGone);
        (_, string html) = await GetAsync(api, RefundsPath, "mod|api");
        html = WebUtility.HtmlDecode(html);

        Assert.Contains("€12.50 for Bobby", html);
        Assert.Contains("They paid Ally for: Ladder", html);
        Assert.Contains(reason, html);
        Assert.Contains("Failed on 2 July at 00:30. Stripe knows this payment as 33333333-3333-3333-3333-333333333333", html);
        Assert.Contains("Only do this once Bobby has their €12.50.", html);
    }

    [Theory]
    [InlineData("Retry", "retry", HttpStatusCode.NoContent, null)]
    [InlineData("Settle", "settlement", HttpStatusCode.NoContent, null)]
    [InlineData("Retry", "retry", HttpStatusCode.Conflict, "Something changed before your click")]
    [InlineData("Settle", "settlement", HttpStatusCode.ServiceUnavailable, "Part of coop-market isn't responding.")]
    public async Task Should_LetAModeratorDealWithAFailedRefund(string handler, string action, HttpStatusCode answer, string? problem)
    {
        using StubApi api = FailedRefundsApi(isShareGone: false);
        api.Statuses[$"{RefundsAddress}/{RefundId}/{action}"] = answer;
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "mod|api");
        using var form = new FormUrlEncodedContent([new("__RequestVerificationToken", TokenIn(await client.GetStringAsync(RefundsPath)))]);
        using HttpResponseMessage response = await client.PostAsync($"{RefundsPath}?handler={handler}&id={RefundId}", form);

        Assert.Contains(api.Requests, request => request.StartsWith($"POST {RefundsAddress}/{RefundId}/{action}", StringComparison.Ordinal));
        Assert.Equal(problem is null ? RefundsPath : null, response.Headers.Location?.OriginalString);
        if (problem is not null)
            Assert.Contains(problem, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Theory]
    [InlineData("Moderator", true, true)]
    [InlineData("Moderator", false, false)]
    [InlineData("Editor", true, false)]
    public async Task Should_TellModeratorsThatARefundFailed(string role, bool hasFailed, bool isTold)
    {
        using StubApi api = FailedRefundsApi(isShareGone: false);
        api.Others["/api/v1/me"] = $$"""{"sub":"alice","roles":["{{role}}"]}""";
        api.Others["/api/v1/requests"] = "[]";
        api.Others["/api/v1/alerts"] = """{"urgent":[],"alerts":[],"hasMore":false}""";
        if (!hasFailed)
            api.Others[RefundsAddress] = """{"refunds":[],"hasMore":false}""";
        (_, string html) = await GetAsync(api, "/activity", Alice);

        Assert.Equal(role == "Moderator", html.Contains($"href=\"{RefundsPath}\""));
        Assert.Equal(isTold, html.Contains("Someone is waiting for their money"));
    }

    [Fact]
    public async Task Should_TellTheModerator_That_TheCommissionShrinksToo()
    {
        using var api = new StubApi(
            HttpStatusCode.OK, WithPayment(Paid.Replace("\"platformShareCents\":0,\"netCents\":125000", "\"platformShareCents\":6250,\"netCents\":118750")));
        string html = WebUtility.HtmlDecode((await GetAsync(api, "/moderation" + ClaimPath, "mod|api")).Html);
        Assert.Contains("Up to €1,250.00. It goes back to their card. Ally and coop-market each get less, in proportion.", html);
    }

    private static string WithRefund(string exchange, string status) => exchange.Replace(
        "\"checkoutOpen\":false",
        $"\"checkoutOpen\":false,\"refunds\":[{{\"cents\":50000,\"status\":\"{status}\",\"refundedAtUtc\":{(status == "Refunded" ? "\"2026-07-02T10:00:00+00:00\"" : "null")}}}]");

    /// <summary>The claim that a moderator sees, about a loan with this payment.</summary>
    private static string WithPayment(string exchange) => ClaimCase.Replace(
        "\"inReturn\":\"Eggs\"", "\"inReturn\":\"Eggs\"," + exchange.Trim()[exchange.Trim().IndexOf("\"payment\"", StringComparison.Ordinal)..]);

    private static StubApi FailedRefundsApi(bool isShareGone) => new(HttpStatusCode.OK, "{}")
    {
        Others =
        {
            [RefundsAddress] =
                $$"""{"refunds":[{"id":"{{RefundId}}","exchangeId":"33333333-3333-3333-3333-333333333333","listingTitle":"Ladder","ownerName":"Ally","payerName":"Bobby","cents":1250,"isShareGone":{{Json(isShareGone)}},"failedAtUtc":"2026-07-01T23:30:00+00:00"}],"hasMore":false}"""
        }
    };

    private static string TokenIn(string html) =>
        Regex.Match(html, "<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
}
