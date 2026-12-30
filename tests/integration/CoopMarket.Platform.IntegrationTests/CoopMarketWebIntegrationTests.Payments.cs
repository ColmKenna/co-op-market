using System.Net;
using System.Text.RegularExpressions;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Terms with money in them, and paying it.</summary>
public sealed partial class CoopMarketWebIntegrationTests
{
    private const string Unpaid =
        """
        "paymentsEnabled":true,"canConfirm":false,"payment":{"grossCents":125000,"platformShareCents":null,"netCents":null,"paidAtUtc":null,"checkoutOpen":false}
        """;

    private const string BeingPaid =
        """
        "paymentsEnabled":true,"canConfirm":false,"payment":{"grossCents":125000,"platformShareCents":null,"netCents":null,"paidAtUtc":null,"checkoutOpen":true}
        """;

    private const string Paid =
        """
        "paymentsEnabled":true,"canConfirm":true,"payment":{"grossCents":125000,"platformShareCents":0,"netCents":125000,"paidAtUtc":"2026-07-01T23:30:00+00:00","checkoutOpen":false}
        """;

    private const string PaymentAddress = ExchangeAddress + "/payment";
    private const string TermsId = "66666666-6666-6666-6666-666666666666";
    private const string OtherAmount = """{"id":"99999999-9999-9999-9999-999999999999","isYours":false,"inReturn":"Eggs","returnBy":"2026-07-10","amountCents":500}""";

    [Theory]
    [InlineData(true, Unpaid, "You agreed to pay €1,250.00.", "Pay €1,250.00", false, "once you have paid €1,250.00")]
    [InlineData(true, BeingPaid, "You started paying €1,250.00, but it isn't complete.", "Continue paying €1,250.00", true, "once you have paid €1,250.00")]
    [InlineData(false, Unpaid, "Waiting for Ally to pay €1,250.00.", null, false, "once Ally has paid €1,250.00")]
    [InlineData(false, BeingPaid, "Waiting for Ally to pay €1,250.00.", null, false, "once Ally has paid €1,250.00")]
    [InlineData(true, Paid, "You paid €1,250.00.</strong> We received it on 2 July at 00:30.", null, false, null)]
    [InlineData(false, Paid, "Your share is €1,250.00.", null, false, null)]
    public async Task Should_KeepHandoverLockedForBoth_Until_TheSeekerPaid(
        bool isYours, string payment, string message, string? pay, bool canStop, string? locked)
    {
        using StubApi api = PaidExchangeApi(isYours, payment);
        string html = await GetPaymentPageAsync(api);

        Assert.Contains("<h2>Payment</h2>", html);
        Assert.Contains(message, html);
        Assert.Equal(pay is null ? [] : [pay], Regex.Matches(html, "btn-primary\">((?:Pay|Continue paying) [^<]+)</button>").Select(match => match.Groups[1].Value));
        Assert.Equal(canStop, html.Contains(">Stop this payment</button>"));
        Assert.Equal(locked is null, html.Contains(">It changed hands</button>"));
        if (locked is not null)
            Assert.Contains($"Both of you can confirm it here {locked}.", html);
        Assert.DoesNotContain("The return date has passed.", html);
    }

    [Theory]
    [InlineData(true, "Ally gets their share once both of you confirm")]
    [InlineData(false, "Your share is €1,187.50, after coop-market's commission of €62.50. You get it once both of you confirm")]
    public async Task Should_ShowTheCommission_Once_ItIsPaid(bool isYours, string text)
    {
        string paid = Paid.Replace("\"platformShareCents\":0,\"netCents\":125000", "\"platformShareCents\":6250,\"netCents\":118750");
        using StubApi api = PaidExchangeApi(isYours, "\"commissionPercent\":5.0," + paid);
        string html = await GetPaymentPageAsync(api);

        Assert.Contains(text, html);
        // The amount can't change any more.
        Assert.DoesNotContain("coop-market keeps", html);
    }

    [Theory]
    [InlineData(true, "coop-market keeps 2.5%, and Ally gets the rest.")]
    [InlineData(false, "coop-market keeps 2.5%, and you get the rest.")]
    public async Task Should_ShowTheCommission_Before_TheyAgree(bool isYours, string hint)
    {
        using StubApi api = PaidExchangeApi(
            isYours, "\"commissionPercent\":2.50," + Unpaid, proposed: OtherAmount.Replace("500}", "500,\"netCents\":488}"));
        api.Others[ExchangeAddress] = api.Others[ExchangeAddress].Replace("\"amountCents\":125000", "\"amountCents\":125000,\"netCents\":121875");
        string html = await GetPaymentPageAsync(api);

        Assert.Contains(hint, html);
        // Whoever pays only has to know the price.
        Assert.Equal(!isYours, html.Contains("<dd>€4.88, after coop-market's commission of €0.12</dd>"));
        Assert.Equal(!isYours, html.Contains(
            "Waiting for Ally to pay €1,250.00. Your share is €1,218.75, after coop-market's commission of €31.25. We tell you once it is paid."));
    }

    [Theory]
    [InlineData(Unpaid)]
    [InlineData(Paid)]
    public async Task Should_NotMentionACommission_When_ThereIsNone(string payment)
    {
        using StubApi api = PaidExchangeApi(isYours: false, "\"commissionPercent\":0," + payment, proposed: OtherAmount.Replace("500}", "500,\"netCents\":500}"));
        string html = await GetPaymentPageAsync(api);
        Assert.DoesNotContain("commission", html);
        Assert.DoesNotContain("coop-market keeps", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ShowNoPayment_When_TheTermsIncludeNoMoney(bool paymentsEnabled)
    {
        using StubApi api = PaidExchangeApi(isYours: true, $"\"canConfirm\":true,\"payment\":null,\"paymentsEnabled\":{Json(paymentsEnabled)}", amountCents: null);
        string html = await GetPaymentPageAsync(api);

        Assert.DoesNotContain("<h2>Payment</h2>", html);
        Assert.DoesNotContain("€", html);
        Assert.Contains(">It changed hands</button>", html);
        Assert.Equal(paymentsEnabled, html.Contains("id=\"amount\""));
    }

    [Fact]
    public async Task Should_AskForANewReturnDateBeforePaying_When_ItHasPassed()
    {
        using StubApi api = PaidExchangeApi(isYours: true, Unpaid);
        string html = await GetPaymentPageAsync(api, now: "2026-07-11T10:00:00Z");

        Assert.Contains("€1,250.00 isn't paid yet. Agree on a new return date below first.", html);
        Assert.Contains("The return date has passed.", html);
        Assert.DoesNotContain(">Pay €1,250.00</button>", html);
    }

    [Theory]
    [InlineData(true, BeingPaid, "while you are paying €1,250.00")]
    [InlineData(false, BeingPaid, "while Ally is paying €1,250.00")]
    [InlineData(true, Paid, "because €1,250.00 is already paid")]
    [InlineData(true, Unpaid, null)]
    public async Task Should_NotOfferAnotherAmount_When_OneIsPaidOrBeingPaid(bool isYours, string payment, string? reason)
    {
        using StubApi api = PaidExchangeApi(isYours, payment, proposed: OtherAmount);
        string html = await GetPaymentPageAsync(api);

        Assert.Contains("<dd>€5.00</dd>", html);
        Assert.Equal(reason is null, html.Contains(">Accept these terms</button>"));
        if (reason is not null)
            Assert.Contains($"This can't be accepted {reason}", html.Replace(", because", " because"));
    }

    [Theory]
    [InlineData(Unpaid, "value=\"5.00\"", false)]
    [InlineData(Paid, "value=\"1250.00\"", true)]
    public async Task Should_FixTheAmountInTheForm_Once_ItIsPaid(string payment, string value, bool isFixed)
    {
        using StubApi api = PaidExchangeApi(isYours: true, payment, proposed: OtherAmount);
        string amount = FindControlTag(await GetPaymentPageAsync(api), "amount");

        Assert.Contains(value, amount);
        Assert.Equal(isFixed, amount.Contains("readonly"));
    }

    [Theory]
    [InlineData(true, "You get back the €1,250.00 that you paid.")]
    [InlineData(false, "Ally gets back the €1,250.00 that they paid.")]
    public async Task Should_SayWhatGoesBack_Before_TheyCancel(bool isYours, string text)
    {
        using StubApi paid = PaidExchangeApi(isYours, Paid);
        Assert.Contains(text, await GetPaymentPageAsync(paid));
        using StubApi unpaid = PaidExchangeApi(isYours, Unpaid);
        Assert.DoesNotContain("back the €", await GetPaymentPageAsync(unpaid));
    }

    [Theory]
    [InlineData("""{"url":"https://checkout.stripe.com/c/pay/cs_test_1"}""", "https://checkout.stripe.com/c/pay/cs_test_1")]
    [InlineData("""{"url":null}""", RequestPath)]
    public async Task Should_SendTheSeekerToPay_Unless_ItIsPaidAlready(string answer, string location)
    {
        using StubApi api = PaidExchangeApi(isYours: true, Unpaid);
        api.Others[PaymentAddress] = answer;
        (HttpStatusCode status, string? address, _) = await PostPaymentAsync(api, "Pay", new() { ["termsId"] = TermsId });

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Equal(location, address);
        Assert.Contains($"POST {PaymentAddress} {{\"termsId\":\"{TermsId}\"}}", api.Requests);
    }

    [Theory]
    [InlineData("Pay", PaymentAddress)]
    [InlineData("StopPayment", PaymentAddress + "/expire")]
    public async Task Should_LetTheSeekerTryAgain_When_ThePaymentServiceIsDown(string handler, string address)
    {
        using StubApi api = PaidExchangeApi(isYours: true, BeingPaid);
        api.Statuses[address] = HttpStatusCode.ServiceUnavailable;
        (HttpStatusCode status, _, string html) = await PostPaymentAsync(api, handler, new() { ["termsId"] = TermsId });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("The payment service isn't responding.", html);
        Assert.DoesNotContain("Part of coop-market isn't responding.", html);
        Assert.Contains(">Continue paying €1,250.00</button>", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)]
    public async Task Should_CheckThePayment_When_TheSeekerComesBackFromPaying(HttpStatusCode answer, HttpStatusCode expected)
    {
        using StubApi api = PaidExchangeApi(isYours: true, BeingPaid);
        api.Statuses[PaymentAddress + "/check"] = answer;
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, MidExchange());
        using HttpClient client = CreateClient(factory, Alice);
        using HttpResponseMessage response = await client.GetAsync($"{RequestPath}?handler=Payment");

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.Redirect ? RequestPath : null, response.Headers.Location?.OriginalString);
        Assert.Contains($"POST {PaymentAddress}/check", api.Requests);
        Assert.Equal(
            expected == HttpStatusCode.OK,
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()).Contains("The payment service isn't responding."));
    }

    [Fact]
    public async Task Should_KeepAClearedAmountBlank_When_TheProposalNeedsCorrecting()
    {
        using StubApi api = PaidExchangeApi(isYours: true, Unpaid, respond: request => request.Method == HttpMethod.Put
            ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson("inReturn", "Say what is given in return."))
            : null);
        (HttpStatusCode status, _, string html) = await PostPaymentAsync(
            api, "Propose", new() { ["messageId"] = TermsId, ["inReturn"] = "", ["returnBy"] = "2026-07-10", ["amount"] = "" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("value=", FindControlTag(html, "amount"));
    }

    [Fact]
    public async Task Should_SendTheAmount_And_ShowWhatIsWrongWithIt()
    {
        using StubApi api = PaidExchangeApi(isYours: true, Unpaid, respond: request => request.Method == HttpMethod.Put
            ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson("amount", "Enter an amount such as 12.50."))
            : null);
        (_, _, string html) = await PostPaymentAsync(
            api, "Propose", new() { ["messageId"] = TermsId, ["inReturn"] = "Eggs", ["returnBy"] = "2026-07-10", ["amount"] = "ten" });

        Assert.Contains(api.Requests, request => request.StartsWith("PUT", StringComparison.Ordinal) && request.Contains("\"amount\":\"ten\""));
        string amount = FindControlTag(html, "amount");
        Assert.Contains("value=\"ten\"", amount);
        Assert.Contains("aria-invalid=\"true\"", amount);
        Assert.Contains("<details open=\"open\">", html);
    }

    [Fact]
    public async Task Should_ShowModeratorsTheAgreedMoney()
    {
        using var api = new StubApi(HttpStatusCode.OK, ClaimCase.Replace("\"inReturn\":\"Eggs\"", "\"inReturn\":\"Eggs\",\"amountCents\":1250"));
        (_, string html) = await GetAsync(api, "/moderation" + ClaimPath, "mod|api");

        Assert.Contains("In return: Eggs. Money: €12.50. Back by 10 July 2026", WebUtility.HtmlDecode(html));
    }

    private static StubApi PaidExchangeApi(
        bool isYours, string payment, string? proposed = null, string status = "Agreed", int? amountCents = 125000,
        Func<HttpRequestMessage, HttpResponseMessage?>? respond = null)
    {
        string exchange = WithHandover(status, payment);
        if (amountCents is { } cents)
            exchange = exchange.Replace("\"inReturn\":\"Eggs\"", $"\"inReturn\":\"Eggs\",\"amountCents\":{cents}");
        if (proposed is not null)
            exchange = exchange.Replace("\"proposed\":null", "\"proposed\":" + proposed);
        return new StubApi(
            HttpStatusCode.OK,
            Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"").Replace("\"isYours\":false", $"\"isYours\":{Json(isYours)}"))
        {
            Others =
            {
                [ExchangeAddress] = exchange
            },
            Respond = respond
        };
    }

    /// <summary>A day before the agreed return date.</summary>
    private static FakeTimeProvider MidExchange() => new(new DateTimeOffset(2026, 7, 9, 10, 0, 0, TimeSpan.Zero));

    private static async Task<string> GetPaymentPageAsync(StubApi api, string? now = null)
    {
        FakeTimeProvider clock = now is null
            ? MidExchange()
            : new FakeTimeProvider(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        (HttpStatusCode status, string html) = await GetAsync(api, RequestPath, Alice, clock: clock);
        Assert.Equal(HttpStatusCode.OK, status);
        return WebUtility.HtmlDecode(html);
    }

    /// <summary>Posts a form of the request page, with the token that the page gave.</summary>
    private static async Task<(HttpStatusCode Status, string? Location, string Html)> PostPaymentAsync(
        StubApi api, string handler, Dictionary<string, string> fields)
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, MidExchange());
        using HttpClient client = CreateClient(factory, Alice);
        string page = await client.GetStringAsync(RequestPath);
        Assert.Contains($"action=\"{RequestPath}?handler={handler}\"", page);
        fields["__RequestVerificationToken"] =
            Regex.Match(page, "<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

        using var form = new FormUrlEncodedContent(fields);
        using HttpResponseMessage response = await client.PostAsync($"{RequestPath}?handler={handler}", form);
        return (response.StatusCode, response.Headers.Location?.OriginalString,
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }
}
