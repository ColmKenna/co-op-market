using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers how Bob gets back what he paid Alice for the ladder: €12.50, or a part of it.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class RefundTests(SqlServerFixture sqlServer) : BorrowedLadderTests(sqlServer)
{
    private readonly SharingPaymentTests.Checkout _checkout = new();
    private readonly PayoutTests.Provider _payouts = new() { Status = PayoutStatus.Ready };
    private readonly Provider _provider = new();
    private readonly SharingPaymentOptions _options = new();
    private HttpClient _moderator = null!;
    private string Path => $"/api/v1/exchanges/{RequestId}";

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddSingleton<ISharingCheckout>(_checkout).AddSingleton<IPayoutProvider>(_payouts).AddSingleton<IRefundProvider>(_provider)
            .AddSingleton(Options.Create(_options));

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _moderator = SignInAs("mod", "Moderator");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_RefundEverything_And_TellBoth_When_ItEndsBeforeTheHandover(bool isSuspension)
    {
        await SetUpPayoutsAsync();
        await PayAsync(await ProposePriceAsync());
        Guid alice = (await RequestAsync(Bob)).GetProperty("memberId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, isSuspension
            ? await StatusOfAsync(SignInAs("root", "SysAdmin").PutAsJsonAsync(
                $"/api/v1/suspensions/{Guid.NewGuid()}", new { memberId = alice, reason = "You sold a drill" }))
            : await CloseAsync(Alice, "It broke"));
        await WaitForRefundAsync("Refunded");

        Assert.Equal((RequestId, 1250), Assert.Single(_provider.Sent));
        foreach (HttpClient client in new[] { Alice, Bob })
        {
            Assert.Single(await AlertsAsync(client), alert => Read(alert) == ("RefundStarted", RequestId, "Ladder", null));
            Assert.Equal(("Refunded", 1250, true), await RefundAsync(client));
            Assert.Equal(0, (await ExchangeAsync(client)).GetProperty("payment").GetProperty("netCents").GetInt32());
        }

        Clock.AdjustTime(Clock.GetUtcNow().AddDays(2));
        await KeepTimeAsync();
        Assert.Equal((1, 0, 0), (_provider.Tries, _provider.TakenBack.Count, _payouts.Tries));
    }

    [Fact]
    public async Task Should_RefundAPaymentThatArrives_After_TheyCancelled()
    {
        Guid terms = await ProposePriceAsync();
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, terms));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Bob.PostAsJsonAsync($"{Path}/payment", new { termsId = terms })));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, "Changed my mind"));
        _checkout.Paid = true;
        await WaitForRefundAsync("Refunded");

        Assert.Equal((RequestId, 1250), Assert.Single(_provider.Sent));
        Assert.DoesNotContain(await AlertsAsync(Alice), alert => Read(alert).Item1 is "SharingPaymentReceived" or "PayoutSetupNeeded");
    }

    [Fact]
    public async Task Should_GiveBackWhatAModeratorDecided_And_TakeItFromTheOwner()
    {
        await SetUpPayoutsAsync();
        await LendAsync();
        await WaitForAsync(() => Task.FromResult(_payouts.Sent.Count == 1));
        await RaiseAsync();
        await DisputeAsync(Bob);

        foreach (string wrong in new[] { "12.51", "0", "five" })
            Assert.Equal(["refund"], await ErrorsAsync(TryDecideAsync(wrong)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(TryDecideAsync("5.00")));
        await WaitForRefundAsync("Refunded");

        Assert.Equal((ClaimId, 500), Assert.Single(_provider.Sent));
        Assert.Equal((Assert.Single(_payouts.Sent.Keys), 500), Assert.Single(_provider.TakenBack));
        foreach (HttpClient client in new[] { Alice, Bob })
        {
            Assert.Equal(("Refunded", 500, true), await RefundAsync(client));
            Assert.Equal(750, (await ExchangeAsync(client)).GetProperty("payment").GetProperty("netCents").GetInt32());
        }

        JsonElement seen = (await _moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/claims/{ClaimId}")).GetProperty("loan");
        Assert.Equal(500, Assert.Single(seen.GetProperty("payment").GetProperty("refunds").EnumerateArray()).GetProperty("cents").GetInt32());
        Assert.Equal(0, await WaitingAsync());
    }

    [Fact]
    public async Task Should_GiveBackTheSamePartOfTheCommission_When_TheOwnerWasPaid()
    {
        _options.CommissionPercent = 5;
        await SetUpPayoutsAsync();
        await LendAsync();
        await WaitForAsync(() => Task.FromResult(_payouts.Sent.Count == 1));
        Assert.Equal(1188, Assert.Single(_payouts.Sent.Values).Cents);
        await RaiseAsync();
        await DisputeAsync(Bob);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(TryDecideAsync("5.00")));
        await WaitForRefundAsync("Refunded");

        // Bob gets 500 back: 475 from Alice, and 25 of the platform's 62.
        Assert.Equal((ClaimId, 500), Assert.Single(_provider.Sent));
        Assert.Equal((Assert.Single(_payouts.Sent.Keys), 475), Assert.Single(_provider.TakenBack));
        JsonElement payment = (await ExchangeAsync(Alice)).GetProperty("payment");
        Assert.Equal((37, 713), (payment.GetProperty("platformShareCents").GetInt32(), payment.GetProperty("netCents").GetInt32()));
    }

    [Fact]
    public async Task Should_KeepNoCommission_When_ItIsCancelled()
    {
        _options.CommissionPercent = 5;
        await PayAsync(await ProposePriceAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Alice, "It broke"));
        await WaitForRefundAsync("Refunded");

        Assert.Equal((RequestId, 1250), Assert.Single(_provider.Sent));
        JsonElement payment = (await ExchangeAsync(Alice)).GetProperty("payment");
        Assert.Equal((0, 0), (payment.GetProperty("platformShareCents").GetInt32(), payment.GetProperty("netCents").GetInt32()));
    }

    [Fact]
    public async Task Should_RefundNothing_When_NothingWasPaid()
    {
        await HandOverAsync();
        await RaiseAsync();
        await DisputeAsync(Bob);
        Assert.Equal(["refund"], await ErrorsAsync(TryDecideAsync("5")));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(TryDecideAsync(" ")));
        Assert.Equal(0, await WithAsync<ExchangesDbContext, int>(db => db.Refunds.CountAsync()));
    }

    [Theory]
    [InlineData("5", 0, 750)]
    [InlineData("12.50", 0, 0)]
    [InlineData("5", 5, 713)]
    [InlineData("12.50", 5, 0)]
    public async Task Should_PassOnOnlyTheRest_When_TheOwnerHadNothingYet(string refund, int commission, int rest)
    {
        _options.CommissionPercent = commission;
        await LendAsync();
        await RaiseAsync();
        await DisputeAsync(Bob);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(TryDecideAsync(refund)));
        await WaitForRefundAsync("Refunded");
        Assert.Equal(rest, await WaitingAsync());

        await SetUpPayoutsAsync();
        if (rest > 0)
            await WaitForAsync(() => Task.FromResult(!_payouts.Sent.IsEmpty));
        else
            await WithAsync<Payouts, bool>(async payouts =>
            {
                await payouts.KeepTimeAsync(CancellationToken.None);
                return true;
            });
        Assert.Equal(rest > 0 ? [rest] : [], _payouts.Sent.Values.Select(transfer => transfer.Cents));
        Assert.Empty(_provider.TakenBack);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_FirstFindOutWhatTheOwnerGot_When_TheTransferIsInDoubt(bool hasMoved)
    {
        await SetUpPayoutsAsync();
        _payouts.Fault = hasMoved ? PayoutTests.Fault.AnswerLost : PayoutTests.Fault.Unreachable;
        await LendAsync();
        await WaitForAsync(() => Task.FromResult(_payouts.Tries == 1));
        await RaiseAsync();
        await DisputeAsync(Bob);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(TryDecideAsync("5")));
        await KeepTimeAsync();
        Assert.Equal(0, _provider.Tries);

        _payouts.Fault = PayoutTests.Fault.None;
        Clock.Advance(TimeSpan.FromMinutes(61));
        await WaitForRefundAsync("Refunded");
        await WaitForAsync(async () => await WaitingAsync() == 0);
        Assert.Equal(hasMoved ? 1250 : 750, Assert.Single(_payouts.Sent.Values).Cents);
        Assert.Equal(hasMoved ? [500] : [], _provider.TakenBack.Select(taken => taken.Cents));
    }

    [Fact]
    public async Task Should_AskAModeratorToStepIn_When_StripeCannotRefund()
    {
        _provider.Answer = RefundOutcome.Failed;
        await PayAsync(await ProposePriceAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Alice, "It broke"));
        await WaitForRefundAsync("Failed");

        JsonElement failed = Assert.Single(await FailedAsync(_moderator));
        Assert.Equal((RequestId, "Ladder", "Ally", "Bobby", 1250, false), (
            failed.GetProperty("id").GetGuid(), failed.GetProperty("listingTitle").GetString(), failed.GetProperty("ownerName").GetString(),
            failed.GetProperty("payerName").GetString(), failed.GetProperty("cents").GetInt32(), failed.GetProperty("isShareGone").GetBoolean()));
        Assert.DoesNotContain(await AlertsAsync(Bob), alert => Read(alert).Item1 == "RefundStarted");

        // Nobody decides about their own money.
        HttpClient moderatingBob = SignInAs("bob", "Moderator");
        Assert.Empty(await FailedAsync(moderatingBob));
        foreach (HttpClient client in new[] { Carol, moderatingBob })
        foreach (string action in new[] { "retry", "settlement" })
            Assert.Equal(HttpStatusCode.Forbidden, await DealAsync(action, client: client));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.GetAsync("/api/v1/moderation/refunds")));
        Assert.Equal(HttpStatusCode.NotFound, await DealAsync("retry", Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NoContent, await DealAsync("retry"));
        await WaitForAsync(() => Task.FromResult(_provider.Tries == 2));
        await WaitForRefundAsync("Failed");
        // Stripe would repeat its refusal to the same key.
        Assert.Equal(2, _provider.Keys.Distinct().Count());

        _provider.Answer = RefundOutcome.Succeeded;
        Assert.Equal(HttpStatusCode.NoContent, await DealAsync("retry"));
        await WaitForRefundAsync("Refunded");
        Assert.Empty(await FailedAsync(_moderator));
        Assert.Equal(HttpStatusCode.Conflict, await DealAsync("retry"));
        Assert.Equal(HttpStatusCode.Conflict, await DealAsync("settlement"));
    }

    [Fact]
    public async Task Should_NotPayFromOurOwnMoney_When_TheOwnersShareIsGone()
    {
        await SetUpPayoutsAsync();
        await LendAsync();
        await WaitForAsync(() => Task.FromResult(_payouts.Sent.Count == 1));
        await RaiseAsync();
        await DisputeAsync(Bob);
        _provider.IsShareGone = true;
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(TryDecideAsync("12.50")));
        await WaitForRefundAsync("Failed");
        Assert.Equal(0, _provider.Tries);
        Assert.True(Assert.Single(await FailedAsync(_moderator)).GetProperty("isShareGone").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await DealAsync("settlement", ClaimId));
        Assert.Equal(("Settled", 1250, false), await RefundAsync(Bob));
        Assert.Empty(await FailedAsync(_moderator));
        Assert.Equal(HttpStatusCode.Conflict, await DealAsync("retry", ClaimId));
        Assert.Equal("mod", await WithAsync<ExchangesDbContext, string?>(db => db.Refunds.Select(refund => refund.SettledBy).SingleAsync()));
    }

    [Fact]
    public async Task Should_NotRefundTwice_When_StripeDoesNotSayThatItDid()
    {
        _provider.LosesAnswer = true;
        await PayAsync(await ProposePriceAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, "Changed my mind"));
        await WaitForAsync(() => Task.FromResult(_provider.Tries == 1));
        Clock.AdjustTime(Clock.GetUtcNow().AddMinutes(30));
        await KeepTimeAsync();
        Assert.Equal(1, _provider.Tries);
        Assert.Equal(("Started", 1250, false), await RefundAsync(Bob));

        _provider.LosesAnswer = false;
        Clock.Advance(TimeSpan.FromMinutes(31));
        await WaitForRefundAsync("Refunded");
        Assert.Single(_provider.Sent);
    }

    [Fact]
    public async Task Should_SayWhenItArrived_And_NoticeWhenTheBankSendsItBack()
    {
        _provider.Answer = RefundOutcome.Pending;
        await PayAsync(await ProposePriceAsync());
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, "Changed my mind"));
        await WaitForAsync(async () => (await AlertsAsync(Bob)).Any(alert => Read(alert).Item1 == "RefundStarted"));
        Assert.Equal(("Started", 1250, false), await RefundAsync(Bob));

        _provider.Answer = RefundOutcome.Succeeded;
        Clock.Advance(TimeSpan.FromHours(1));
        await WaitForRefundAsync("Refunded");
        _provider.Answer = RefundOutcome.Failed;
        Clock.Advance(TimeSpan.FromDays(1));
        await WaitForRefundAsync("Failed");

        Assert.Equal(("Failed", 1250, false), await RefundAsync(Bob));
        Assert.Single(await FailedAsync(_moderator));
        Assert.Single(await AlertsAsync(Bob), alert => Read(alert).Item1 == "RefundStarted");
    }

    private async Task<Guid> ProposePriceAsync()
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync(
            $"{Path}/proposals/{id}", new { inReturn = "Nothing", amount = "12.50", returnBy = "2026-07-10" })));
        return id;
    }

    private async Task PayAsync(Guid terms)
    {
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, terms));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Bob.PostAsJsonAsync($"{Path}/payment", new { termsId = terms })));
        _checkout.Paid = true;
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Path}/payment/check", null)));
    }

    /// <summary>Bob pays, and then the loan starts.</summary>
    private async Task LendAsync()
    {
        Guid terms = await ProposePriceAsync();
        await PayAsync(terms);
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
    }

    private async Task SetUpPayoutsAsync()
    {
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Alice.PostAsync("/api/v1/payouts/link", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync("/api/v1/payouts/check", null)));
    }

    private async Task<long> WaitingAsync() =>
        (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/payouts")).GetProperty("waitingCents").GetInt64();

    private async Task<HttpResponseMessage> TryDecideAsync(string refund)
    {
        int steps = (await _moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/claims/{ClaimId}")).GetProperty("steps").GetInt32();
        return await _moderator.PostAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/decision",
            new { decision = "OwnerAtFault", reason = "The crack is old", refund, steps });
    }

    private Task<HttpStatusCode> DealAsync(string action, Guid? id = null, HttpClient? client = null) =>
        StatusOfAsync((client ?? _moderator).PostAsync($"/api/v1/moderation/refunds/{id ?? RequestId}/{action}", null));

    private static async Task<JsonElement[]> FailedAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/moderation/refunds")).GetProperty("refunds").EnumerateArray()];

    /// <summary>What a member sees of the only refund.</summary>
    private async Task<(string? Status, int Cents, bool HasDate)> RefundAsync(HttpClient client)
    {
        JsonElement refund = Assert.Single(
            (await ExchangeAsync(client)).GetProperty("payment").GetProperty("refunds").EnumerateArray());
        return (refund.GetProperty("status").GetString(), refund.GetProperty("cents").GetInt32(),
            refund.GetProperty("refundedAtUtc").ValueKind == JsonValueKind.String);
    }

    private Task WaitForRefundAsync(string status) => WaitForAsync(async () =>
        (await ExchangeAsync(Bob)).GetProperty("payment").GetProperty("refunds").EnumerateArray()
        .Any(refund => refund.GetProperty("status").GetString() == status));

    private Task KeepTimeAsync() => WithAsync<SharingRefunds, bool>(async refunds =>
    {
        await refunds.KeepTimeAsync(CancellationToken.None);
        return true;
    });

    /// <summary>Stands in for Stripe. The job calls it from another thread than the test.</summary>
    private sealed class Provider : IRefundProvider
    {
        private int _tries;

        /// <summary>What Stripe says to a new refund, and about one that it knows.</summary>
        public RefundOutcome Answer { get; set; } = RefundOutcome.Succeeded;

        public bool LosesAnswer { get; set; }
        public bool IsShareGone { get; set; }
        public int Tries => _tries;
        public ConcurrentQueue<string> Keys { get; } = new();
        public ConcurrentQueue<(Guid Id, int Cents)> Sent { get; } = new();
        public ConcurrentQueue<(string Transfer, int Cents)> TakenBack { get; } = new();
        public bool IsConfigured => true;

        public Task<bool?> TakeBackAsync(string transferId, int cents, string key, CancellationToken cancellationToken)
        {
            if (!IsShareGone)
                TakenBack.Enqueue((transferId, cents));
            return Task.FromResult<bool?>(!IsShareGone);
        }

        public Task<RefundResult> RefundAsync(Guid id, int cents, string sessionId, string key, CancellationToken cancellationToken)
        {
            Assert.Equal("session", sessionId);
            Interlocked.Increment(ref _tries);
            Keys.Enqueue(key);
            if (Answer == RefundOutcome.Failed)
                return Task.FromResult(new RefundResult(RefundOutcome.Failed));
            if (!Sent.Contains((id, cents)))
                Sent.Enqueue((id, cents));
            return Task.FromResult(LosesAnswer ? new RefundResult(RefundOutcome.Unknown) : new RefundResult(Answer, $"re_{id:N}"));
        }

        public Task<RefundResult> ReadAsync(string stripeId, int cents, CancellationToken cancellationToken) =>
            Task.FromResult(new RefundResult(Answer, stripeId));
    }
}
