using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class SharingPaymentTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private readonly Checkout _checkout = new();
    private string Path => $"/api/v1/exchanges/{RequestId}";

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddSingleton<ISharingCheckout>(_checkout);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
    }

    [Fact]
    public async Task OnlySeekerCanPayCurrentTermsAndBothWaitForVerifiedPayment()
    {
        Guid terms = await AgreePriceAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await PayAsync(Alice, terms));
        Assert.Equal(HttpStatusCode.Forbidden, await PayAsync(Carol, terms));
        Assert.Equal(HttpStatusCode.Conflict, await PayAsync(Bob, Guid.NewGuid()));
        Assert.Equal(0, _checkout.Created);
        foreach (HttpClient party in new[] { Bob, Alice })
        {
            JsonElement exchange = await ExchangeAsync(party);
            Assert.Equal(1250, exchange.GetProperty("agreed").GetProperty("amountCents").GetInt32());
            Assert.False(exchange.GetProperty("canConfirm").GetBoolean());
            Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(party, terms));
        }

        _checkout.Unavailable = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await PayAsync(Bob, terms));
        _checkout.Unavailable = false;
        using HttpResponseMessage response = await Bob.PostAsJsonAsync($"{Path}/payment", new { termsId = terms, amountCents = 1 });
        response.EnsureSuccessStatusCode();
        Assert.Equal(1250, _checkout.Cents);
        Assert.Equal("https://checkout.stripe.com/test", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        Assert.Equal(1, _checkout.Created);
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(Bob, terms));

        _checkout.Paid = true;
        await Task.WhenAll(CheckAsync(), CheckAsync());
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        Assert.Equal(1, _checkout.Created);
        JsonElement receipt = (await ExchangeAsync(Alice)).GetProperty("payment");
        Assert.Equal(1250, receipt.GetProperty("grossCents").GetInt32());
        Assert.Equal(0, receipt.GetProperty("platformShareCents").GetInt32());
        Assert.Equal(1250, receipt.GetProperty("netCents").GetInt32());
        Assert.True(receipt.GetProperty("paidAtUtc").GetDateTimeOffset() <= Clock.GetUtcNow());
        Assert.False(receipt.TryGetProperty("sessionId", out _));
        Assert.Single(await AlertsAsync(Alice), alert => Read(alert) == ("PayoutSetupNeeded", RequestId, "Ladder", "Bobby"));
        Assert.True((await ExchangeAsync(Bob)).GetProperty("canConfirm").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
    }

    [Fact]
    public async Task OpenSessionMustExpireBeforeChangingPriceAndFreeTermsNeedNoCheckout()
    {
        Guid terms = await AgreePriceAsync();
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        var free = Guid.NewGuid();
        await ProposeAsync(Alice, id: free);
        Assert.Equal(HttpStatusCode.Conflict, await AgreeAsync(Bob, free));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.PostAsync($"{Path}/payment/expire", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Path}/payment/expire", null)));
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, free));
        Assert.Equal(HttpStatusCode.Conflict, await PayAsync(Bob, terms));
        Assert.Equal(HttpStatusCode.Conflict, await PayAsync(Bob, free));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, free));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, free));
    }

    [Fact]
    public async Task BackgroundCheckRecordsPaymentEvenIfSeekerDoesNotReturn()
    {
        Guid terms = await AgreePriceAsync();
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        var free = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await ProposeAsync(Alice, id: free));
        _checkout.Paid = true;
        Clock.Advance(TimeSpan.FromMinutes(2));
        await WithAsync<SharingPayments, bool>(async payments =>
        {
            await payments.CheckDueAsync(CancellationToken.None);
            return true;
        });
        Assert.True((await ExchangeAsync(Bob)).GetProperty("canConfirm").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await AgreeAsync(Bob, free));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
    }

    [Fact]
    public async Task OnceItIsPaidOnlyTheOtherTermsCanChange()
    {
        await PayInFullAsync();
        foreach (string? amount in new[] { null, "20" })
            Assert.Equal(["amount"], await ErrorsAsync(ProposePriceAsync(Guid.NewGuid(), amount, "2026-07-12")));

        var later = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(ProposePriceAsync(later, "12.50", "2026-07-12")));
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, later));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, later));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, later));
        Assert.Equal(1, _checkout.Created);
    }

    [Fact]
    public async Task StoppingAPaymentThatWentThroughRecordsIt()
    {
        Guid terms = await AgreePriceAsync();
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        _checkout.Paid = true;
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Path}/payment/expire", null)));
        Assert.Equal(1250, (await ExchangeAsync(Bob)).GetProperty("payment").GetProperty("netCents").GetInt32());
    }

    [Fact]
    public async Task StoppingAPaymentFailsWhileItsPageStaysOpen()
    {
        Guid terms = await AgreePriceAsync();
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        _checkout.CannotExpire = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOfAsync(Bob.PostAsync($"{Path}/payment/expire", null)));
        Assert.True((await ExchangeAsync(Bob)).GetProperty("payment").GetProperty("checkoutOpen").GetBoolean());
    }

    [Fact]
    public async Task ModeratorsSeeTheMoneyInAReportedConversation()
    {
        await AgreePriceAsync();
        using HttpResponseMessage reported = await Bob.PutAsJsonAsync(
            $"/api/v1/reports/{Guid.NewGuid()}", new { subjectType = "Conversation", subjectId = RequestId, reason = "Unsafe", details = "Look" });
        reported.EnsureSuccessStatusCode();
        Guid report = (await reported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caseId").GetGuid();
        using HttpClient moderator = SignInAs("mod", "Moderator");
        using HttpResponseMessage opened = await moderator.PostAsync($"/api/v1/moderation/cases/{report}/conversation", null);
        opened.EnsureSuccessStatusCode();
        JsonElement message = Assert.Single((await opened.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal(1250, message.GetProperty("amountCents").GetInt32());
    }

    private async Task PayInFullAsync()
    {
        Guid terms = await AgreePriceAsync();
        Assert.Equal(HttpStatusCode.OK, await PayAsync(Bob, terms));
        _checkout.Paid = true;
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
    }

    private Task<HttpResponseMessage> ProposePriceAsync(Guid id, string? amount, string returnBy) =>
        Alice.PutAsJsonAsync($"{Path}/proposals/{id}", new { inReturn = "Nothing", amount, returnBy });

    private async Task<Guid> AgreePriceAsync()
    {
        var id = Guid.NewGuid();
        string url = $"{Path}/proposals/{id}";
        Assert.Equal(["amount"], await ErrorsAsync(Alice.PutAsJsonAsync(url, new { inReturn = "Nothing", amount = "0.001", returnBy = "2026-07-10" })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync(url, new { inReturn = "Nothing", amount = "12.50", returnBy = "2026-07-10" })));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Alice.PutAsJsonAsync(url, new { inReturn = "Nothing", amount = "1", returnBy = "2026-07-10" })));
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, id));
        return id;
    }

    private Task<HttpStatusCode> PayAsync(HttpClient client, Guid termsId) =>
        StatusOfAsync(client.PostAsJsonAsync($"{Path}/payment", new { termsId }));

    private Task<HttpStatusCode> CheckAsync() => StatusOfAsync(Bob.PostAsync($"{Path}/payment/check", null));

    internal sealed class Checkout : ISharingCheckout
    {
        public bool IsConfigured => true;
        public bool Unavailable { get; set; }
        public bool Paid { get; set; }
        public bool CannotExpire { get; set; }
        public int Created { get; private set; }
        public int Cents { get; private set; }

        public Task<CheckoutSession?> CreateAsync(Guid exchangeId, int cents, string key, CancellationToken cancellationToken)
        {
            if (Unavailable)
                return Task.FromResult<CheckoutSession?>(null);
            Created++;
            Cents = cents;
            return ReadAsync(exchangeId, cents, "session", false, cancellationToken);
        }

        public Task<CheckoutSession?> ReadAsync(Guid exchangeId, int cents, string sessionId, bool expire, CancellationToken cancellationToken) =>
            // Stripe refuses to expire a session that is paid.
            Task.FromResult<CheckoutSession?>(expire && (Paid || CannotExpire) ? null : new(sessionId,
                Paid ? CheckoutStatus.Paid : expire ? CheckoutStatus.Expired : CheckoutStatus.Open,
                Paid || expire ? null : "https://checkout.stripe.com/test"));
    }
}
