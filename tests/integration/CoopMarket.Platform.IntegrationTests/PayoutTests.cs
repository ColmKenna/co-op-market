using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers how Alice gets the €12.50 that Bob pays her for the ladder.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PayoutTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private readonly SharingPaymentTests.Checkout _checkout = new();
    private readonly Provider _provider = new();
    private readonly SharingPaymentOptions _options = new();
    private string Path => $"/api/v1/exchanges/{RequestId}";

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddSingleton<ISharingCheckout>(_checkout).AddSingleton<IPayoutProvider>(_provider).AddSingleton(Options.Create(_options));

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
    }

    [Fact]
    public async Task Should_HoldTheMoney_Until_TheSharerSetsUpPayouts()
    {
        Assert.Null(await PromptAsync(Alice));
        Guid terms = await ProposePriceAsync();
        Assert.Equal("NotStarted", await PromptAsync(Alice));
        Assert.Null(await PromptAsync(Bob));

        await PayAsync(terms);
        Assert.Single(await AlertsAsync(Alice), alert => Read(alert) == ("PayoutSetupNeeded", RequestId, "Ladder", "Bobby"));
        Assert.DoesNotContain(await AlertsAsync(Alice), alert => Read(alert).Item1 == "SharingPaymentReceived");
        Assert.Equal(("NotStarted", 0), await PayoutsAsync());
        await HandOverAsync(terms);
        await KeepTimeAsync();
        Assert.Equal(("NotStarted", 1250), await PayoutsAsync());

        Assert.Equal(HttpStatusCode.OK, await StartAsync());
        Assert.Equal(HttpStatusCode.OK, await StartAsync());
        Assert.Equal(["alice@example.com"], _provider.Emails);
        Assert.Equal([false, false], _provider.Links);
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        await KeepTimeAsync();
        Assert.Equal(("Unfinished", 1250), await PayoutsAsync());
        Assert.Empty(_provider.Sent);

        _provider.Status = PayoutStatus.Ready;
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        await WaitForTransferAsync();
        Assert.Equal(("Ready", 0), await PayoutsAsync());
        Assert.Equal(new PayoutTransfer(RequestId, 1250, "session", "acct_1"), Assert.Single(_provider.Sent.Values));
        Assert.Null(await PromptAsync(Alice));

        Clock.AdjustTime(Clock.GetUtcNow().AddHours(3));
        await KeepTimeAsync();
        Assert.Equal(1, _provider.Tries);
    }

    [Fact]
    public async Task Should_PassTheMoneyOn_Once_ItChangedHands()
    {
        await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, await StartAsync());
        Assert.Equal([false, true], _provider.Links);

        Guid terms = await ProposePriceAsync();
        await PayAsync(terms);
        await KeepTimeAsync();
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
        await KeepTimeAsync();
        Assert.Equal(0, _provider.Tries);
        Assert.Equal(("Ready", 0), await PayoutsAsync());

        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
        await WaitForTransferAsync();
        Assert.Single(await AlertsAsync(Alice), alert => Read(alert) == ("SharingPaymentReceived", RequestId, "Ladder", "Bobby"));
        Assert.DoesNotContain(await AlertsAsync(Alice), alert => Read(alert).Item1 == "PayoutSetupNeeded");
    }

    [Fact]
    public async Task Should_KeepTheCommissionThatTheSharerSaw_When_TheRateChanges()
    {
        await SetUpAsync();
        _options.CommissionPercent = 5;
        Guid terms = await ProposePriceAsync();
        JsonElement exchange = await ExchangeAsync(Alice);
        Assert.Equal(5, exchange.GetProperty("commissionPercent").GetDecimal());
        Assert.Equal(1188, exchange.GetProperty("proposed").GetProperty("netCents").GetInt32());

        _options.CommissionPercent = 10;
        await PayAsync(terms);
        Assert.Equal((1250, 62, 1188), await SplitAsync());

        // Another date for the same money is fine, although it is paid already.
        Guid later = await ProposePriceAsync("2026-07-12");
        Assert.Equal(1188, (await ExchangeAsync(Alice)).GetProperty("proposed").GetProperty("netCents").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, later));
        await HandOverAsync(later);
        await WaitForTransferAsync();
        Assert.Equal(1188, Assert.Single(_provider.Sent.Values).Cents);
        Assert.Equal((1250, 62, 1188), await SplitAsync());
    }

    [Fact]
    public async Task Should_UseTheNewRate_For_AnotherAmount()
    {
        _options.CommissionPercent = 5;
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, await ProposePriceAsync()));
        _options.CommissionPercent = 10;
        Guid terms = await ProposePriceAsync(amount: "20");
        await PayAsync(terms);
        Assert.Equal((2000, 200, 1800), await SplitAsync());
        await HandOverAsync(terms);
        Assert.Equal(("NotStarted", 1800), await PayoutsAsync());
    }

    [Fact]
    public async Task Should_NotPayTwice_When_StripeDoesNotSayThatItDid()
    {
        await SetUpAsync();
        _provider.Fault = Fault.AnswerLost;
        await PayAndHandOverAsync();
        await WaitForAsync(() => Task.FromResult(_provider.Tries == 1));
        Clock.AdjustTime(Clock.GetUtcNow().AddMinutes(30));
        await KeepTimeAsync();
        Assert.Equal(("Ready", 1250), await PayoutsAsync());

        _provider.Fault = Fault.None;
        Clock.Advance(TimeSpan.FromMinutes(31));
        await WaitForTransferAsync();
        Assert.Equal(1, _provider.Tries);
        Assert.Single(_provider.Sent);
    }

    [Fact]
    public async Task Should_TellTheSharer_And_TryAgain_When_StripeRefusesTheTransfer()
    {
        await SetUpAsync();
        _provider.Fault = Fault.Refused;
        _provider.Status = PayoutStatus.Unfinished;
        await PayAndHandOverAsync();
        await WaitForAsync(async () => await CountProblemsAsync() == 1);
        Assert.Equal(("Unfinished", 1250), await PayoutsAsync());

        _provider.Fault = Fault.None;
        _provider.Status = PayoutStatus.Ready;
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        Clock.Advance(TimeSpan.FromMinutes(61));
        await WaitForTransferAsync();
        // Stripe would repeat its refusal to the same key.
        Assert.Equal(2, _provider.Keys.Distinct().Count());
        Assert.Equal(1, await CountProblemsAsync());
    }

    [Fact]
    public async Task Should_TellTheSharerOnce_When_TheirBankReturnsTheMoney()
    {
        await SetUpAsync();
        await PayAndHandOverAsync();
        await WaitForTransferAsync();
        Assert.Equal(0, await CountProblemsAsync());

        _provider.Latest = new BankPayout("po_1", HasFailed: true);
        Clock.Advance(TimeSpan.FromHours(6));
        await WaitForAsync(async () => await CountProblemsAsync() == 1);
        Assert.NotEqual(JsonValueKind.Null, (await GetPayoutsAsync()).GetProperty("failedAtUtc").ValueKind);
        await WaitForAsync(() => Task.FromResult(EmailSender.Sent.ToArray().Any(email => email.Body.Contains("/account/payouts"))));

        // Stripe stops the account as well. That isn't news.
        _provider.Status = PayoutStatus.Unfinished;
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        Assert.Equal(1, await CountProblemsAsync());

        _provider.Status = PayoutStatus.Ready;
        _provider.Latest = new BankPayout("po_2", HasFailed: false);
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
        Assert.Equal(JsonValueKind.Null, (await GetPayoutsAsync()).GetProperty("failedAtUtc").ValueKind);
        Assert.Equal(1, await CountProblemsAsync());
    }

    [Fact]
    public async Task Should_KeepTheSeekersMoney_When_TheyCancelledFirst()
    {
        await PayAsync(await ProposePriceAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, "Changed my mind"));
        await SetUpAsync();
        await KeepTimeAsync();

        Assert.Equal(0, _provider.Tries);
        Assert.Equal(("Ready", 0), await PayoutsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_FindOutWhereTheMoneyIs_When_TheAccountStopsDuringTheTransfer(bool hasMoved)
    {
        await SetUpAsync();
        _provider.Fault = hasMoved ? Fault.AnswerLost : Fault.Unreachable;
        await PayAndHandOverAsync();
        await WaitForAsync(() => Task.FromResult(_provider.Tries == 1));
        _provider.Status = PayoutStatus.Unfinished;
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());

        _provider.Fault = Fault.None;
        Clock.Advance(TimeSpan.FromMinutes(61));
        await WaitForAsync(() => WithAsync<ExchangesDbContext, bool>(
            db => db.Exchanges.AnyAsync(exchange => exchange.Payment!.NextTransferAtUtc == null)));
        await KeepTimeAsync();

        Assert.Equal(1, _provider.Tries);
        Assert.Equal(hasMoved, await IsPassedOnAsync());
    }

    [Fact]
    public async Task Should_LetTheSharerLeaveOnlyOnceTheyGotTheirMoney_And_CloseTheirAccount()
    {
        Guid terms = await ProposePriceAsync();
        await PayAsync(terms);
        await HandOverAsync(terms);
        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await LeaveAsync());

        await SetUpAsync();
        await WaitForTransferAsync();
        _provider.IsEmpty = false;
        Assert.Equal(HttpStatusCode.Accepted, await LeaveAsync());
        await WaitForAsync(() => Task.FromResult(_provider.Closings == 1));
        Assert.Equal(1, await CountAccountsAsync());

        _provider.IsEmpty = true;
        Clock.Advance(TimeSpan.FromHours(25));
        await WaitForAsync(async () => await CountAccountsAsync() == 0);
        Assert.Equal(2, _provider.Closings);
    }

    [Fact]
    public async Task Should_AskToTryLater_When_StripeIsDown()
    {
        _provider.IsDown = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StartAsync());
        Assert.Equal(0, await CountAccountsAsync());

        _provider.IsDown = false;
        await SetUpAsync();
        _provider.IsDown = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StartAsync());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await CheckAsync());
        Assert.Equal(("Ready", 0), await PayoutsAsync());
    }

    [Fact]
    public async Task Should_StopAskingStripe_When_NothingHappensForAMonth()
    {
        await SetUpAsync();
        Clock.Advance(TimeSpan.FromDays(31));
        await WaitForAsync(() => WithAsync<ExchangesDbContext, bool>(
            db => db.PayoutAccounts.AnyAsync(account => account.NextCheckAtUtc == null)));
    }

    private async Task<Guid> ProposePriceAsync(string returnBy = "2026-07-10", string amount = "12.50")
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync(
            $"{Path}/proposals/{id}", new { inReturn = "Nothing", amount, returnBy })));
        return id;
    }

    /// <summary>What Bob paid, what the platform keeps and what Alice gets.</summary>
    private async Task<(int Gross, int Platform, int Net)> SplitAsync()
    {
        JsonElement payment = (await ExchangeAsync(Alice)).GetProperty("payment");
        return (payment.GetProperty("grossCents").GetInt32(), payment.GetProperty("platformShareCents").GetInt32(),
            payment.GetProperty("netCents").GetInt32());
    }

    private async Task PayAsync(Guid terms)
    {
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, terms));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Bob.PostAsJsonAsync($"{Path}/payment", new { termsId = terms })));
        _checkout.Paid = true;
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Path}/payment/check", null)));
    }

    private async Task HandOverAsync(Guid terms)
    {
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
    }

    private async Task PayAndHandOverAsync()
    {
        Guid terms = await ProposePriceAsync();
        await PayAsync(terms);
        await HandOverAsync(terms);
    }

    private Task<HttpStatusCode> StartAsync() => StatusOfAsync(Alice.PostAsync("/api/v1/payouts/link", null));
    private Task<HttpStatusCode> CheckAsync() => StatusOfAsync(Alice.PostAsync("/api/v1/payouts/check", null));

    private async Task SetUpAsync()
    {
        _provider.Status = PayoutStatus.Ready;
        Assert.Equal(HttpStatusCode.OK, await StartAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CheckAsync());
    }

    private Task<JsonElement> GetPayoutsAsync() => Alice.GetFromJsonAsync<JsonElement>("/api/v1/payouts");

    private async Task<(string?, long)> PayoutsAsync()
    {
        JsonElement payouts = await GetPayoutsAsync();
        return (payouts.GetProperty("status").GetString(), payouts.GetProperty("waitingCents").GetInt64());
    }

    /// <summary>What the page of the exchange knows about the member's payouts.</summary>
    private async Task<string?> PromptAsync(HttpClient client) => (await ExchangeAsync(client)).GetProperty("payouts").GetString();

    private async Task<bool> IsPassedOnAsync() =>
        (await ExchangeAsync(Alice)).GetProperty("payment").GetProperty("passedOnAtUtc").ValueKind != JsonValueKind.Null;

    private Task WaitForTransferAsync() => WaitForAsync(IsPassedOnAsync);

    private async Task<int> CountProblemsAsync() =>
        (await AlertsAsync(Alice)).Count(alert => Read(alert) is ("PayoutFailed", _, "", null));

    private Task<int> CountAccountsAsync() => WithAsync<ExchangesDbContext, int>(db => db.PayoutAccounts.CountAsync());

    private Task KeepTimeAsync() => WithAsync<Payouts, bool>(async payouts =>
    {
        await payouts.KeepTimeAsync(CancellationToken.None);
        return true;
    });

    private async Task<HttpStatusCode> LeaveAsync()
    {
        using HttpClient client = OpenVisitor();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"alice|api||alice|{Clock.GetUtcNow().AddMinutes(-1).ToUnixTimeSeconds()}");
        return await StatusOfAsync(client.DeleteAsync("/api/v1/members/me"));
    }

    internal enum Fault
    {
        None,
        Refused,
        Unreachable,

        /// <summary>The money moves, but nobody hears about it.</summary>
        AnswerLost
    }

    /// <summary>Stands in for Stripe. The job calls it from another thread than the test.</summary>
    internal sealed class Provider : IPayoutProvider
    {
        private int _tries;
        private int _closings;

        public PayoutStatus Status { get; set; } = PayoutStatus.Unfinished;
        public BankPayout? Latest { get; set; }
        public Fault Fault { get; set; }
        public bool IsDown { get; set; }
        public bool IsEmpty { get; set; } = true;
        public ConcurrentQueue<string> Emails { get; } = new();
        public ConcurrentQueue<bool> Links { get; } = new();
        public ConcurrentQueue<string> Keys { get; } = new();
        public ConcurrentDictionary<string, PayoutTransfer> Sent { get; } = new();
        public int Tries => _tries;
        public int Closings => _closings;
        public bool IsConfigured => true;

        public Task<string?> CreateAccountAsync(Guid memberId, string email, CancellationToken cancellationToken)
        {
            if (IsDown)
                return Task.FromResult<string?>(null);
            Emails.Enqueue(email);
            return Task.FromResult<string?>($"acct_{Emails.Count}");
        }

        public Task<string?> CreateLinkAsync(string accountId, bool isReady, CancellationToken cancellationToken)
        {
            if (IsDown)
                return Task.FromResult<string?>(null);
            Links.Enqueue(isReady);
            return Task.FromResult<string?>("https://accounts.stripe.com/r/1");
        }

        public Task<PayoutStatus?> ReadStatusAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult<PayoutStatus?>(IsDown ? null : Status);

        public Task<BankPayout?> FindLatestPayoutAsync(string accountId, CancellationToken cancellationToken) => Task.FromResult(Latest);

        public Task<TransferResult> FindTransferAsync(PayoutTransfer transfer, CancellationToken cancellationToken) =>
            Task.FromResult(Sent.FirstOrDefault(sent => sent.Value.ExchangeId == transfer.ExchangeId).Key is { } id
                ? new TransferResult(TransferOutcome.Sent, id)
                : new TransferResult(TransferOutcome.NotSent));

        public Task<TransferResult> SendTransferAsync(PayoutTransfer transfer, string key, CancellationToken cancellationToken)
        {
            Fault fault = Fault;
            Interlocked.Increment(ref _tries);
            Keys.Enqueue(key);
            if (fault == Fault.Refused)
                return Task.FromResult(new TransferResult(TransferOutcome.NotSent));
            if (fault != Fault.Unreachable)
                Sent[$"tr_{key}"] = transfer;
            return Task.FromResult(fault == Fault.None
                ? new TransferResult(TransferOutcome.Sent, $"tr_{key}")
                : new TransferResult(TransferOutcome.Unknown));
        }

        public Task<bool> CloseAccountAsync(string accountId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _closings);
            return Task.FromResult(IsEmpty);
        }
    }
}
