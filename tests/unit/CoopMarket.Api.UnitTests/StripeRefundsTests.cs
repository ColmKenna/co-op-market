using System.Net;
using CoopMarket.Api.Modules.Exchanges;
using Microsoft.Extensions.Logging.Abstractions;

namespace CoopMarket.Api.UnitTests;

public sealed class StripeRefundsTests
{
    private const string Session = "/v1/checkout/sessions/cs_test_1";
    private const string Paid = """{"payment_status":"paid","payment_intent":{"id":"pi_1","latest_charge":"ch_1"}}""";
    private const string Refunds = "/v1/refunds";
    private const string Transfer = "/v1/transfers/tr_1";
    private const string Reversals = Transfer + "/reversals";
    private const string Sent =
        """{"id":"re_1","amount":500,"currency":"eur","status":"succeeded","metadata":{"refund_id":"33333333-3333-3333-3333-333333333333"}}""";

    private static readonly Guid Id = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task Should_RefundPartOfTheSeekersOwnPayment()
    {
        using StripeStub stripe = Answering("[]", Sent);

        Assert.Equal(new RefundResult(RefundOutcome.Succeeded, "re_1"), await RefundAsync(stripe));
        Assert.Equal(["GET", "GET", "POST"], stripe.Calls.Select(call => call.Method));
        Assert.Equal("?limit=100&charge=ch_1", stripe.Calls[1].Query);
        Assert.Equal("sharing-refund-key-1", stripe.Calls[2].Key);
        Assert.Equal("charge=ch_1&amount=500&metadata%5Brefund_id%5D=33333333-3333-3333-3333-333333333333", stripe.Calls[2].Body);
    }

    [Theory]
    [InlineData("succeeded", "Succeeded")]
    [InlineData("pending", "Pending")]
    [InlineData("requires_action", "Pending")]
    [InlineData("something_new", "Unknown")]
    public async Task Should_NotRefundTwice_When_StripeDidItBefore(string status, string expected)
    {
        using StripeStub stripe = Answering($"[{Sent.Replace("succeeded", status)}]", Sent);

        Assert.Equal(expected, (await RefundAsync(stripe)).Outcome.ToString());
        Assert.DoesNotContain(stripe.Calls, call => call.Method == "POST");
    }

    [Theory]
    [InlineData("\"succeeded\"", "\"failed\"")]
    [InlineData("\"succeeded\"", "\"canceled\"")]
    [InlineData("33333333-3333", "44444444-4444")]
    [InlineData("""{"refund_id":"33333333-3333-3333-3333-333333333333"}""", "{}")]
    public async Task Should_SendIt_When_OnlyAFailedOrAnotherRefundExists(string part, string changed)
    {
        using StripeStub stripe = Answering($"[{Sent.Replace(part, changed)}]", Sent);

        Assert.Equal(RefundOutcome.Succeeded, (await RefundAsync(stripe)).Outcome);
        Assert.Single(stripe.Calls, call => call.Method == "POST");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Failed")]
    [InlineData(HttpStatusCode.Conflict, "Unknown")]
    [InlineData(HttpStatusCode.TooManyRequests, "Unknown")]
    [InlineData(HttpStatusCode.InternalServerError, "Unknown")]
    [InlineData(null, "Unknown")]
    public async Task Should_SayThatItFailed_OnlyWhen_StripeRefused(HttpStatusCode? status, string expected)
    {
        using StripeStub stripe = Answering("[]", """{"error":{"code":"charge_disputed"}}""");
        stripe.Statuses["POST " + Refunds] = status;

        Assert.Equal(new RefundResult(Enum.Parse<RefundOutcome>(expected)), await RefundAsync(stripe));
    }

    [Theory]
    [InlineData(Session)]
    [InlineData("GET " + Refunds)]
    public async Task Should_SendNothing_Until_StripeSaysWhatHappenedBefore(string address)
    {
        using StripeStub stripe = Answering("[]", Sent);
        stripe.Statuses[address] = HttpStatusCode.BadRequest;

        Assert.Equal(RefundOutcome.Unknown, (await RefundAsync(stripe)).Outcome);
        Assert.DoesNotContain(stripe.Calls, call => call.Method == "POST");
    }

    [Theory]
    [InlineData("succeeded", "Succeeded")]
    [InlineData("pending", "Pending")]
    [InlineData("failed", "Failed")]
    [InlineData("canceled", "Failed")]
    public async Task Should_FindOutWhatBecameOfARefund(string status, string expected)
    {
        using var stripe = new StripeStub { Answers = { [Refunds + "/re_1"] = Sent.Replace("succeeded", status) } };
        Assert.Equal(new RefundResult(Enum.Parse<RefundOutcome>(expected), "re_1"), await ReadAsync(stripe));
    }

    [Theory]
    [InlineData("500", "1")]
    [InlineData("\"eur\"", "\"huf\"")]
    public async Task Should_NotTakeAnotherRefundForThisOne(string part, string changed)
    {
        using var stripe = new StripeStub { Answers = { [Refunds + "/re_1"] = Sent.Replace(part, changed) } };
        Assert.Equal(new RefundResult(RefundOutcome.Unknown), await ReadAsync(stripe));
    }

    [Theory]
    [InlineData(0, "amount=500")]
    [InlineData(200, "amount=300")]
    [InlineData(500, null)]
    public async Task Should_TakeBackOnlyWhatIsStillMissing(int returned, string? body)
    {
        using var stripe = new StripeStub
        {
            Answers = { [Transfer] = $$"""{"id":"tr_1","amount_reversed":{{returned}}}""", [Reversals] = """{"id":"trr_1"}""" }
        };

        Assert.True(await TakeBackAsync(stripe));
        Assert.Equal(body, stripe.Calls.SingleOrDefault(call => call.Method == "POST")?.Body);
        Assert.Equal(body is null ? null : "sharing-reversal-key-1", stripe.Calls[^1].Key);
    }

    [Theory]
    [InlineData(Reversals, HttpStatusCode.BadRequest, false)]
    [InlineData(Reversals, HttpStatusCode.InternalServerError, null)]
    [InlineData(Reversals, null, null)]
    [InlineData(Transfer, HttpStatusCode.BadRequest, null)]
    public async Task Should_SayThatTheShareIsGone_OnlyWhen_StripeRefusedToTakeItBack(string address, HttpStatusCode? status, bool? expected)
    {
        using var stripe = new StripeStub
        {
            Answers = { [Transfer] = """{"id":"tr_1","amount_reversed":0}""", [Reversals] = """{"error":{"code":"balance_insufficient"}}""" },
            Statuses = { [address] = status }
        };
        Assert.Equal(expected, await TakeBackAsync(stripe));
    }

    private static StripeStub Answering(string earlier, string sent) => new()
    {
        Answers = { [Session] = Paid, ["GET " + Refunds] = $$"""{"data":{{earlier}}}""", ["POST " + Refunds] = sent }
    };

    private static StripeRefunds Create(StripeStub stripe) => new(stripe.Open(), NullLogger<StripeRefunds>.Instance);

    private static Task<RefundResult> RefundAsync(StripeStub stripe) =>
        Create(stripe).RefundAsync(Id, 500, "cs_test_1", "key-1", CancellationToken.None);

    private static Task<RefundResult> ReadAsync(StripeStub stripe) => Create(stripe).ReadAsync("re_1", 500, CancellationToken.None);

    private static Task<bool?> TakeBackAsync(StripeStub stripe) =>
        Create(stripe).TakeBackAsync("tr_1", 500, "key-1", CancellationToken.None);
}
