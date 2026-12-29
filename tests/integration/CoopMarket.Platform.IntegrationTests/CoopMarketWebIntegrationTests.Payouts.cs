using System.Net;
using System.Text.RegularExpressions;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>How members get the money that others pay them.</summary>
public sealed partial class CoopMarketWebIntegrationTests
{
    private const string PayoutsPath = "/account/payouts";
    private const string PayoutsAddress = "/api/v1/payouts";
    private const string StripeLink = "https://accounts.stripe.com/r/acct_1#alu_test_1";

    [Theory]
    [InlineData("NotStarted", 0, "Stripe asks who you are", "Set up payouts")]
    [InlineData("Unfinished", 1250, "Stripe holds it until it can pay you.", "Continue on Stripe's website")]
    [InlineData("Checking", 1250, "Stripe is checking your details.", "Open Stripe's website")]
    [InlineData("Ready", 1250, "We send it to your Stripe account shortly.", "See or change your details on Stripe's website")]
    [InlineData("Refused", 0, "Stripe can't pay you.", "Open Stripe's website")]
    public async Task Should_SayHowPayoutsStand(string status, int waiting, string message, string button)
    {
        using StubApi api = PayoutsApi(status, waiting);
        string html = await GetPayoutsPageAsync(api);

        Assert.Contains(message, html);
        Assert.Contains($">{button}</button>", html);
        Assert.Equal(waiting > 0, html.Contains("€12.50 is waiting for you."));
        Assert.DoesNotContain("role=\"alert\"", html);
        Assert.DoesNotContain("couldn't pay into your bank account", html);
    }

    [Fact]
    public async Task Should_SendTheMemberToTheirBankDetails_When_APayoutFailed()
    {
        using StubApi api = PayoutsApi("Ready", failedAt: "\"2026-07-01T23:30:00+00:00\"");
        string html = await GetPayoutsPageAsync(api);

        Assert.Contains("Stripe couldn't pay into your bank account.</strong> We heard about it on 2 July at 00:30. Check your bank details", html);
        Assert.DoesNotContain("You are set up to be paid.", html);
        Assert.Contains("btn-primary\">See or change your details on Stripe's website</button>", html);
    }

    [Fact]
    public async Task Should_OfferNoPayouts_When_PaymentsAreOff()
    {
        using StubApi api = PayoutsApi("NotStarted", isAvailable: false);
        string html = await GetPayoutsPageAsync(api);

        Assert.Contains("Payments between members are unavailable right now.", html);
        Assert.DoesNotContain("Set up payouts", html);
    }

    [Theory]
    [InlineData(null, StripeLink, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, true)]
    public async Task Should_SendTheMemberToStripe(HttpStatusCode? answer, string? location, bool hasFailed)
    {
        using StubApi api = PayoutsApi("NotStarted");
        if (answer is not null)
            api.Statuses[PayoutsAddress + "/link"] = answer;
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        string token = Regex.Match(
            await client.GetStringAsync(PayoutsPath),
            "<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        using var form = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]);
        using HttpResponseMessage response = await client.PostAsync(PayoutsPath, form);

        Assert.Equal(location, response.Headers.Location?.OriginalString);
        string html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Equal(hasFailed, html.Contains("Stripe isn't responding."));
        Assert.Equal(hasFailed, html.Contains(">Set up payouts</button>"));
        Assert.DoesNotContain("Part of coop-market isn't responding.", html);
    }

    [Theory]
    [InlineData("Unfinished", StripeLink)]
    [InlineData("NotStarted", PayoutsPath)]
    public async Task Should_RenewAnOldLink_ButNeverOpenAnAccount(string status, string location)
    {
        using StubApi api = PayoutsApi(status);
        Assert.Equal((HttpStatusCode.Redirect, location), await FollowAsync(api, "Refresh"));
        Assert.Equal(location == StripeLink, api.Requests.Any(request => request.StartsWith($"POST {PayoutsAddress}/link", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, HttpStatusCode.Redirect, PayoutsPath)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK, null)]
    public async Task Should_AskHowItWent_When_TheMemberComesBackFromStripe(HttpStatusCode answer, HttpStatusCode expected, string? location)
    {
        using StubApi api = PayoutsApi("Unfinished");
        api.Statuses[PayoutsAddress + "/check"] = answer;

        Assert.Equal((expected, location), await FollowAsync(api, "Return"));
        Assert.Contains(api.Requests, request => request.StartsWith($"POST {PayoutsAddress}/check", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NotStarted", "Set up payouts</a>")]
    [InlineData("Unfinished", "See your payouts</a>")]
    [InlineData("Refused", "Stripe can't pay you</h2>")]
    [InlineData("Checking", null)]
    [InlineData("Ready", null)]
    [InlineData(null, null)]
    public async Task Should_AskTheOwnerToSetUpPayouts_When_TheTermsIncludeMoney(string? payouts, string? prompt)
    {
        using StubApi api = PaidExchangeApi(isYours: false, WithPayouts(Unpaid, payouts));
        string html = await GetPaymentPageAsync(api);

        Assert.Equal(prompt is not null, html.Contains("href=\"/account/payouts\"", StringComparison.OrdinalIgnoreCase));
        if (prompt is not null)
            Assert.Contains(prompt, html);
        Assert.Contains("Waiting for Ally to pay €1,250.00.", html);
    }

    [Theory]
    [InlineData("\"NotStarted\"", "null", "Stripe holds it until it can pay you.")]
    [InlineData("\"Checking\"", "null", "Stripe is checking your details, and holds the money until that is done.")]
    [InlineData("\"Ready\"", "null", "We send it to your Stripe account shortly.")]
    [InlineData("null", "\"2026-07-02T10:00:00+00:00\"", "It went to your Stripe account on 2 July at 11:00")]
    public async Task Should_TellTheOwnerWhereTheirMoneyIs(string payouts, string passedOn, string expected)
    {
        string payment = Paid.Replace("\"checkoutOpen\":false", $"\"checkoutOpen\":false,\"passedOnAtUtc\":{passedOn}") + $",\"payouts\":{payouts}";
        using StubApi api = PaidExchangeApi(isYours: false, payment, status: "Completed");
        Assert.Contains($"Your share is €1,250.00. {expected}", await GetPaymentPageAsync(api));
        using StubApi before = PaidExchangeApi(isYours: false, payment);
        Assert.Contains("Your share is €1,250.00. You get it once both of you confirm that it changed hands.", await GetPaymentPageAsync(before));
        using StubApi seeker = PaidExchangeApi(isYours: true, payment);
        Assert.Contains("Ally gets it once both of you confirm that it changed hands.", await GetPaymentPageAsync(seeker));
    }

    [Theory]
    [InlineData("PayoutSetupNeeded", "Ally paid for Ladder. Set up payouts to get the money")]
    [InlineData("PayoutFailed", "We can't get your money to your bank account. Check your payout details")]
    public async Task Should_LinkPayoutAlertsToThePayoutsPage(string kind, string text)
    {
        using var api = new StubApi(HttpStatusCode.OK, "[]")
        {
            Others =
            {
                ["/api/v1/alerts"] =
                    $$"""{"urgent":[],"alerts":[{"id":"44444444-4444-4444-4444-444444444440","kind":"{{kind}}","subjectId":"33333333-3333-3333-3333-333333333333","title":"Ladder","actorName":"Ally","createdAtUtc":"2026-07-01T10:00:00+00:00","isSeen":false}],"hasMore":false}""",
                ["/api/v1/me"] = """{"roles":[]}"""
            }
        };
        (_, string html) = await GetAsync(api, "/activity", Alice);

        Assert.Matches($"<a class=\"new\" href=\"/account/payouts[^\"]*\">{Regex.Escape(text)}", WebUtility.HtmlDecode(html));
    }

    [Theory]
    [InlineData(1250, true)]
    [InlineData(0, false)]
    public async Task Should_AskTheMemberToGetTheirMoneyBeforeTheyLeave(int waiting, bool isInTheWay)
    {
        using StubApi api = PayoutsApi("Ready", waiting);
        api.Others["/api/v1/me"] = """{"roles":[]}""";
        api.Others["/api/v1/requests"] = "[]";
        (_, string html) = await GetAsync(api, "/Account/Delete", $"{Alice}|{DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()}");
        html = WebUtility.HtmlDecode(html);

        Assert.Equal(isInTheWay, html.Contains("€12.50 that others paid you hasn't gone to your Stripe account yet"));
        Assert.Equal(!isInTheWay, html.Contains(">Delete my account for good</summary>"));
    }

    private static StubApi PayoutsApi(string status, int waiting = 0, string failedAt = "null", bool isAvailable = true) =>
        new(HttpStatusCode.OK, "{}")
        {
            Others =
            {
                [PayoutsAddress] =
                    $$"""{"isAvailable":{{Json(isAvailable)}},"status":"{{status}}","waitingCents":{{waiting}},"failedAtUtc":{{failedAt}}}""",
                [PayoutsAddress + "/link"] = $$"""{"url":"{{StripeLink}}"}"""
            }
        };

    private static string WithPayouts(string exchange, string? status) =>
        exchange + (status is null ? "" : $",\"payouts\":\"{status}\"");

    private static async Task<string> GetPayoutsPageAsync(StubApi api)
    {
        (HttpStatusCode status, string html) = await GetAsync(api, PayoutsPath, Alice);
        Assert.Equal(HttpStatusCode.OK, status);
        return WebUtility.HtmlDecode(html);
    }

    private static async Task<(HttpStatusCode Status, string? Location)> FollowAsync(StubApi api, string handler)
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        using HttpResponseMessage response = await client.GetAsync($"{PayoutsPath}?handler={handler}");
        return (response.StatusCode, response.Headers.Location?.OriginalString);
    }
}
