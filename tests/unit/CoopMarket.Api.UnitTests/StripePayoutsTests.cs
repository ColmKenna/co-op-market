using System.Net;
using System.Text;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.UnitTests;

public sealed class StripePayoutsTests
{
    private const string AccountId = "acct_1";
    private const string Accounts = "/v2/core/accounts";
    private const string Session = "/v1/checkout/sessions/cs_test_1";
    private const string Paid = """{"payment_status":"paid","payment_intent":{"id":"pi_1","latest_charge":"ch_1"}}""";
    private const string Sent = """{"id":"tr_1","amount":1250,"currency":"eur","destination":"acct_1","livemode":false}""";

    private static readonly PayoutTransfer Transfer =
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), 1250, "cs_test_1", AccountId);

    [Fact]
    public async Task Should_OpenAnAccountThatOnlyReceivesTransfers()
    {
        using var stripe = new Stripe { Answers = { [Accounts] = """{"id":"acct_1"}""" } };
        var member = Guid.Parse("44444444-4444-4444-4444-444444444444");

        Assert.Equal(AccountId, await Create(stripe).CreateAccountAsync(member, "alice@example.com", CancellationToken.None));
        Call call = Assert.Single(stripe.Calls);
        Assert.Equal(("POST", Accounts), (call.Method, call.Address));
        Assert.Equal(("Bearer sk_test_1", "2026-12-16.endive"), (call.Authorization, call.Version));
        Assert.Equal("payout-account-44444444444444444444444444444444", call.Key);
        Assert.StartsWith("application/json", call.ContentType);
        Assert.Equal(
            """{"contact_email":"alice@example.com","dashboard":"express","identity":{"country":"IE","entity_type":"individual"},"configuration":{"recipient":{"capabilities":{"stripe_balance":{"stripe_transfers":{"requested":true}}}}},"defaults":{"responsibilities":{"fees_collector":"application","losses_collector":"application"}}}""",
            call.Body);
    }

    [Theory]
    [InlineData(false, """{"type":"account_onboarding","account_onboarding":{"collection_options":{"fields":"eventually_due"},"refresh_url":"https://market.example/account/payouts?handler=Refresh","return_url":"https://market.example/account/payouts?handler=Return"}}""")]
    [InlineData(true, """{"type":"account_dashboard","account_dashboard":{"refresh_url":"https://market.example/account/payouts?handler=Refresh"}}""")]
    public async Task Should_LinkToWhatTheMemberNeeds(bool isReady, string useCase)
    {
        const string url = "https://accounts.stripe.com/r/acct_1#alu_test_1";
        using var stripe = new Stripe { Answers = { ["/v2/core/account_links"] = $$"""{"url":"{{url}}"}""" } };

        Assert.Equal(url, await Create(stripe).CreateLinkAsync(AccountId, isReady, CancellationToken.None));
        Assert.Equal($$"""{"account":"acct_1","use_case":{{useCase}}}""", Assert.Single(stripe.Calls).Body);
    }

    [Theory]
    [InlineData("https://accounts.stripe.com.example/r")]
    [InlineData("https://stripe.example/r")]
    [InlineData("https://user@accounts.stripe.com/r")]
    [InlineData("http://accounts.stripe.com/r")]
    public async Task Should_NotSendAnyoneToAnotherSite(string url)
    {
        using var stripe = new Stripe { Answers = { ["/v2/core/account_links"] = $$"""{"url":"{{url}}"}""" } };
        Assert.Null(await Create(stripe).CreateLinkAsync(AccountId, isReady: false, CancellationToken.None));
    }

    [Theory]
    [InlineData("active", "", "active", "", PayoutStatus.Ready)]
    [InlineData("active", "", null, "", PayoutStatus.Ready)]
    [InlineData("active", "", "restricted", "provide_info", PayoutStatus.Unfinished)]
    [InlineData("restricted", "provide_info", "restricted", "no_resolution", PayoutStatus.Unfinished)]
    [InlineData("restricted", "", "restricted", "", PayoutStatus.Unfinished)]
    [InlineData("restricted", "no_resolution", "active", "", PayoutStatus.Checking)]
    [InlineData("pending", "", "pending", "", PayoutStatus.Checking)]
    [InlineData("restricted", "contact_stripe", "restricted", "provide_info", PayoutStatus.Refused)]
    [InlineData("rejected", "", "active", "", PayoutStatus.Refused)]
    [InlineData("unsupported", "", "unsupported", "", PayoutStatus.Refused)]
    public async Task Should_KnowHowTheAccountStands(
        string transfers, string transfersNeed, string? payouts, string payoutsNeed, PayoutStatus expected)
    {
        string balance = $"\"stripe_transfers\":{Capability(transfers, transfersNeed)}" +
                         (payouts is null ? "" : $",\"payouts\":{Capability(payouts, payoutsNeed)}");
        using var stripe = new Stripe
        {
            Answers =
            {
                [$"{Accounts}/acct_1"] =
                    """{"id":"acct_1","closed":null,"configuration":{"merchant":null,"recipient":{"applied":true,"capabilities":{"stripe_balance":{""" +
                    balance + "}}}}}"
            }
        };

        Assert.Equal(expected, await Create(stripe).ReadStatusAsync(AccountId, CancellationToken.None));
        Assert.Equal("?include%5B0%5D=configuration.recipient", Assert.Single(stripe.Calls).Query);

        static string Capability(string status, string need) =>
            $$"""{"status":"{{status}}","status_details":[{{(need == "" ? "" : $$"""{"code":"x","resolution":"{{need}}"}""")}}]}""";
    }

    [Theory]
    [InlineData("""{"data":[]}""", null, false)]
    [InlineData("""{"data":[{"id":"po_1","status":"failed"}]}""", "po_1", true)]
    [InlineData("""{"data":[{"id":"po_1","status":"paid"}]}""", "po_1", false)]
    public async Task Should_FindTheLastPaymentToTheMembersBank(string answer, string? id, bool hasFailed)
    {
        using var stripe = new Stripe { Answers = { ["/v1/payouts"] = answer } };

        Assert.Equal(
            id is null ? null : new BankPayout(id, hasFailed),
            await Create(stripe).FindLatestPayoutAsync(AccountId, CancellationToken.None));
        Assert.Equal(AccountId, Assert.Single(stripe.Calls).Account);
    }

    [Fact]
    public async Task Should_TransferTheMoneyFromTheSeekersOwnPayment()
    {
        using var stripe = new Stripe { Answers = { [Session] = Paid, ["/v1/transfers"] = Sent } };

        Assert.Equal(new TransferResult(TransferOutcome.Sent, "tr_1"), await SendAsync(stripe));
        Assert.Equal(["GET", "POST"], stripe.Calls.Select(call => call.Method));
        Assert.Equal("?expand%5B%5D=payment_intent", stripe.Calls[0].Query);
        Assert.Equal("key-1", stripe.Calls[1].Key);
        Assert.Null(stripe.Calls[1].Account);
        Assert.Equal(
            "amount=1250&currency=eur&destination=acct_1&source_transaction=ch_1&transfer_group=sharing-33333333333333333333333333333333",
            stripe.Calls[1].Body);
    }

    [Theory]
    [InlineData("\"paid\"", "\"unpaid\"")]
    [InlineData("\"ch_1\"", "null")]
    public async Task Should_NotTransferAnything_Without_APaidCharge(string part, string changed)
    {
        using var stripe = new Stripe { Answers = { [Session] = Paid.Replace(part, changed), ["/v1/transfers"] = Sent } };

        Assert.Equal(TransferOutcome.Unknown, (await SendAsync(stripe)).Outcome);
        Assert.Equal(["GET"], stripe.Calls.Select(call => call.Method));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "NotSent")]
    [InlineData(HttpStatusCode.Forbidden, "NotSent")]
    [InlineData(HttpStatusCode.Conflict, "Unknown")]
    [InlineData(HttpStatusCode.TooManyRequests, "Unknown")]
    [InlineData(HttpStatusCode.InternalServerError, "Unknown")]
    [InlineData(null, "Unknown")]
    public async Task Should_SayThatNothingMoved_OnlyWhen_StripeRefused(HttpStatusCode? status, string expected)
    {
        using var stripe = new Stripe
        {
            Answers = { [Session] = Paid, ["/v1/transfers"] = """{"error":{"code":"transfers_not_allowed"}}""" },
            Statuses = { ["/v1/transfers"] = status }
        };
        Assert.Equal(expected, (await SendAsync(stripe)).Outcome.ToString());
    }

    [Theory]
    [InlineData("1250", "1")]
    [InlineData("\"eur\"", "\"huf\"")]
    [InlineData("acct_1", "acct_2")]
    [InlineData("false", "true")]
    public async Task Should_NotTakeAnotherTransferForThisOne(string part, string changed)
    {
        using var stripe = new Stripe { Answers = { [Session] = Paid, ["/v1/transfers"] = Sent.Replace(part, changed) } };
        Assert.Equal(new TransferResult(TransferOutcome.Unknown), await SendAsync(stripe));
    }

    [Theory]
    [InlineData("[]", HttpStatusCode.OK, "NotSent")]
    [InlineData("[" + Sent + "]", HttpStatusCode.OK, "Sent")]
    [InlineData("[]", HttpStatusCode.BadRequest, "Unknown")]
    public async Task Should_LookForAnEarlierTransfer(string found, HttpStatusCode status, string expected)
    {
        using var stripe = new Stripe
        {
            Answers = { ["/v1/transfers"] = $$"""{"data":{{found}}}""" }, Statuses = { ["/v1/transfers"] = status }
        };

        Assert.Equal(expected, (await Create(stripe).FindTransferAsync(Transfer, CancellationToken.None)).Outcome.ToString());
        Assert.Equal("?limit=1&transfer_group=sharing-33333333333333333333333333333333", Assert.Single(stripe.Calls).Query);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"id":"acct_1","closed":true}""", true)]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":"not_found"}}""", true)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":"cannot_delete_account_with_balance"}}""", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", false)]
    public async Task Should_CloseAnEmptyAccount(HttpStatusCode status, string answer, bool expected)
    {
        const string address = $"{Accounts}/acct_1/close";
        using var stripe = new Stripe { Answers = { [address] = answer }, Statuses = { [address] = status } };

        Assert.Equal(expected, await Create(stripe).CloseAccountAsync(AccountId, CancellationToken.None));
        Assert.Equal("""{"applied_configurations":["recipient"]}""", Assert.Single(stripe.Calls).Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sk_live_1")]
    public async Task Should_StayOff_Without_ATestKey(string? key)
    {
        using var stripe = new Stripe();
        StripePayouts payouts = Create(stripe, key);

        Assert.False(payouts.IsConfigured);
        Assert.Null(await payouts.CreateAccountAsync(Guid.NewGuid(), "alice@example.com", CancellationToken.None));
        Assert.Equal(TransferOutcome.Unknown, (await payouts.SendTransferAsync(Transfer, "key-1", CancellationToken.None)).Outcome);
        Assert.Empty(stripe.Calls);
    }

    private static Task<TransferResult> SendAsync(Stripe stripe) =>
        Create(stripe).SendTransferAsync(Transfer, "key-1", CancellationToken.None);

    private static StripePayouts Create(Stripe stripe, string? key = "sk_test_1") => new(
        new HttpClient(stripe),
        new ConfigurationBuilder().AddInMemoryCollection([new("SharingPayments:StripeSecretKey", key)]).Build(),
        Options.Create(new ApiEmailOptions { WebsiteUrl = "https://market.example/" }),
        NullLogger<StripePayouts>.Instance);

    private sealed record Call(
        string Method, string Address, string Query, string? Authorization, string? Version, string? Key, string? Account,
        string? ContentType, string Body);

    /// <summary>Answers by address, and fails to connect when the status for one is null.</summary>
    private sealed class Stripe : HttpMessageHandler
    {
        public Dictionary<string, string> Answers { get; } = [];
        public Dictionary<string, HttpStatusCode?> Statuses { get; } = [];
        public List<Call> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            Assert.Equal("https://api.stripe.com", uri.GetLeftPart(UriPartial.Authority));
            Calls.Add(new Call(
                request.Method.Method, uri.AbsolutePath, uri.Query, request.Headers.Authorization?.ToString(),
                Header("Stripe-Version"), Header("Idempotency-Key"), Header("Stripe-Account"),
                request.Content?.Headers.ContentType?.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return (Statuses.TryGetValue(uri.AbsolutePath, out HttpStatusCode? status) ? status : HttpStatusCode.OK) is { } answered
                ? new HttpResponseMessage(answered)
                {
                    Content = new StringContent(Answers[uri.AbsolutePath], Encoding.UTF8, "application/json")
                }
                : throw new HttpRequestException();

            string? Header(string name) =>
                request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.Single() : null;
        }
    }
}
