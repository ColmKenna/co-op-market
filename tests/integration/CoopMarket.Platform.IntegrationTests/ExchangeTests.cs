using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>What happens after Alice said yes to Bob.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ExchangeTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
    }

    [Fact]
    public async Task Should_ShowMessagesToBothInOrder()
    {
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, " Saturday at ten? "));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Alice, "Yes, at the gate."));

        JsonElement[] messages = Messages(await ExchangeAsync(Bob));
        Assert.Equal(["Saturday at ten?", "Yes, at the gate."], messages.Select(message => message.GetProperty("text").GetString()));
        Assert.Equal([true, false], messages.Select(message => message.GetProperty("isYours").GetBoolean()));
        Assert.Equal([false, true], Messages(await ExchangeAsync(Alice)).Select(message => message.GetProperty("isYours").GetBoolean()));
    }

    [Fact]
    public async Task Should_AlertOnceUntilSeen_When_SeveralMessagesArrive()
    {
        for (int i = 0; i < 3; i++)
            await WriteAsync(Bob, $"Message {i}");

        JsonElement alert = Assert.Single(await AlertsAsync(Alice), IsMessage);
        Assert.Equal(("MessageReceived", RequestId, "Ladder", "Bobby"), Read(alert));
        await MarkSeenAsync(Alice, alert);
        await WriteAsync(Bob, "Another");
        Assert.Equal(2, (await AlertsAsync(Alice)).Count(IsMessage));

        static bool IsMessage(JsonElement alert) => alert.GetProperty("kind").GetString() == "MessageReceived";
    }

    [Fact]
    public async Task Should_SendOnce_When_TheFormIsSentTwice()
    {
        var message = Guid.NewGuid();
        HttpStatusCode[] sent = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => WriteAsync(Bob, "Hello", message)));
        var proposal = Guid.NewGuid();
        HttpStatusCode[] proposed = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ProposeAsync(Bob, id: proposal)));

        Assert.All(sent.Concat(proposed), answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(2, Messages(await ExchangeAsync(Bob)).Length);
        // The same ID can't hide something new.
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, "Something else", message));

        HttpStatusCode[] agreed = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AgreeAsync(Alice, proposal)));
        Assert.Contains(HttpStatusCode.NoContent, agreed);
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, proposal));
        Assert.Equal("Agreed", await ExchangeStatusAsync());
        Assert.False(await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_RecordTheTermsAndPromiseTheItem_When_TheOtherAccepts()
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, "A dozen eggs", id: proposal);
        Assert.Equal("TermsProposed", (await AlertsAsync(Alice))[0].GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.Conflict, await AgreeAsync(Bob, proposal)); // his own
        Assert.True(await IsOfferedAsync());

        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, proposal));

        foreach (HttpClient member in new[] { Alice, Bob })
        {
            JsonElement exchange = await ExchangeAsync(member);
            Assert.Equal("Agreed", exchange.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, exchange.GetProperty("proposed").ValueKind);
            Assert.Equal("A dozen eggs", exchange.GetProperty("agreed").GetProperty("inReturn").GetString());
            Assert.Equal("2026-07-10", exchange.GetProperty("agreed").GetProperty("returnBy").GetString());
        }

        Assert.Equal(("TermsAgreed", RequestId, "Ladder", "Ally"), Read((await AlertsAsync(Bob))[0]));
        Assert.False(await IsOfferedAsync());
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Carol, id: Guid.NewGuid()));
        JsonElement nearby = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=10");
        Assert.Empty(nearby.GetProperty("listings").EnumerateArray());
    }

    [Fact]
    public async Task Should_KeepTheAgreedTerms_Until_AChangeIsAccepted()
    {
        await AgreeOnAsync("Eggs");
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        await ProposeAsync(Alice, "Eggs and jam", id: first);
        Assert.Equal("Eggs", await AgreedAsync());

        // An answer to terms that were replaced meanwhile doesn't count.
        await ProposeAsync(Alice, "Jam", id: second);
        Assert.Equal(HttpStatusCode.Conflict, await AgreeAsync(Bob, first));
        Assert.Equal("Eggs", await AgreedAsync());
        Assert.False(await IsOfferedAsync());

        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Bob, second));
        Assert.Equal("Jam", await AgreedAsync());

        async Task<string?> AgreedAsync() =>
            (await ExchangeAsync(Bob)).GetProperty("agreed").GetProperty("inReturn").GetString();
    }

    [Fact]
    public async Task Should_EndWithoutAReason_When_NothingIsAgreed()
    {
        await ProposeAsync(Bob);
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, null));

        JsonElement exchange = await ExchangeAsync(Alice);
        Assert.Equal("Abandoned", exchange.GetProperty("status").GetString());
        Assert.False(exchange.GetProperty("closedByYou").GetBoolean());
        Assert.Equal(JsonValueKind.Null, exchange.GetProperty("proposed").ValueKind);
        Assert.Equal(("ExchangeAbandoned", RequestId, "Ladder", "Bobby"), Read((await AlertsAsync(Alice))[0]));
        Assert.Empty(await RequestsAsync(Alice));

        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Alice, "Wait"));
        Assert.Equal(HttpStatusCode.Conflict, await ProposeAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await CloseAsync(Alice, "Too late"));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob, id: Guid.NewGuid()));
    }

    [Fact]
    public async Task Should_NeedAReasonAndOfferTheItemAgain_When_CancelledAfterAgreeing()
    {
        await AgreeOnAsync("Eggs");
        Assert.Equal(HttpStatusCode.BadRequest, await CloseAsync(Alice, " "));
        Assert.Equal("Agreed", await ExchangeStatusAsync());

        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Alice, "It broke"));

        JsonElement exchange = await ExchangeAsync(Bob);
        Assert.Equal("Cancelled", exchange.GetProperty("status").GetString());
        Assert.Equal("It broke", exchange.GetProperty("closeReason").GetString());
        Assert.Equal("Eggs", exchange.GetProperty("agreed").GetProperty("inReturn").GetString());
        Assert.Equal(("ExchangeCancelled", RequestId, "Ladder", "Ally"), Read((await AlertsAsync(Bob))[0]));
        Assert.True(await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_StayHidden_When_TheOwnerHadMarkedItUnavailable()
    {
        await AgreeOnAsync("Eggs");
        using HttpResponseMessage hidden =
            await Alice.PutAsJsonAsync($"/api/v1/listings/{ListingId}/availability", new { isAvailable = false });
        await CloseAsync(Alice, "It broke");
        Assert.False(await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_PromiseTheItemToOnlyOne_When_TwoExchangesAreOpen()
    {
        var other = Guid.NewGuid();
        await AskAsync(Carol, id: other);
        await AnswerAsync(Alice, accept: true, id: other);
        Guid forBob = Guid.NewGuid(), forCarol = Guid.NewGuid();
        await ProposeAsync(Alice, id: forBob);
        await ProposeAsync(Alice, id: forCarol, exchange: other);

        HttpStatusCode[] answers = await Task.WhenAll(AgreeAsync(Bob, forBob), AgreeAsync(Carol, forCarol, other));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Order());
        bool bobHasIt = answers[0] == HttpStatusCode.NoContent;

        // Ending the other exchange must not take it from the one who has it.
        await CloseAsync(bobHasIt ? Carol : Bob, null, bobHasIt ? other : RequestId);
        Assert.False(await IsOfferedAsync());
        await CloseAsync(bobHasIt ? Bob : Carol, "Changed my mind", bobHasIt ? RequestId : other);
        Assert.True(await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_NeverStayPromisedToAnEndedExchange_When_AcceptingAndEndingCollide()
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, id: proposal);

        await Task.WhenAll(AgreeAsync(Alice, proposal), CloseAsync(Bob, "Changed my mind"));

        string? status = await ExchangeStatusAsync();
        Assert.Contains(status, new[] { "Agreed", "Abandoned", "Cancelled" });
        Assert.Equal(status != "Agreed", await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_OfferTheItemAgain_When_TheApiStoppedBeforeItCould()
    {
        await AgreeOnAsync("Eggs");
        await WithAsync<ExchangesDbContext, int>(async db =>
        {
            Exchange exchange = await db.Exchanges.SingleAsync();
            exchange.Close(Guid.NewGuid(), "It broke", Clock.GetUtcNow());
            return await db.SaveChangesAsync();
        });

        Assert.False(await IsOfferedAsync());
        await WaitForAsync(IsOfferedAsync);
    }

    [Fact]
    public async Task Should_KeepThePromisedListing_When_ItsOwnerDeletesIt()
    {
        await AgreeOnAsync("Eggs");
        using HttpResponseMessage promised = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");
        Assert.Equal(HttpStatusCode.Conflict, promised.StatusCode);
        Assert.Equal("Agreed", await ExchangeStatusAsync());

        await CloseAsync(Bob, "Changed my mind");
        using HttpResponseMessage free = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");
        Assert.Equal(HttpStatusCode.NoContent, free.StatusCode);
        Assert.Equal("Eggs", (await ExchangeAsync(Bob)).GetProperty("agreed").GetProperty("inReturn").GetString());
    }

    [Fact]
    public async Task Should_EndTheTalks_When_TheListingIsDeletedBeforeTheyAgree()
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Alice, id: proposal);
        using HttpResponseMessage deleted = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal("Abandoned", await ExchangeStatusAsync());
        Assert.Equal(("ListingRemoved", RequestId, "Ladder", "Ally"), Read((await AlertsAsync(Bob))[0]));
        Assert.Equal(HttpStatusCode.Conflict, await AgreeAsync(Bob, proposal));
    }

    [Fact]
    public async Task Should_NotAgree_When_TheReturnDateHasPassed()
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, id: proposal);
        Clock.Advance(TimeSpan.FromDays(10));
        Assert.Equal(HttpStatusCode.Conflict, await AgreeAsync(Alice, proposal));
        Assert.True(await IsOfferedAsync());
    }

    [Theory]
    [InlineData("inReturn", " ", "2026-07-10")]
    [InlineData("returnBy", "Eggs", null)]
    [InlineData("returnBy", "Eggs", "2026-06-30")]
    [InlineData("returnBy", "Eggs", "2027-07-02")]
    public async Task Should_SayWhatToCorrect(string field, string inReturn, string? returnBy)
    {
        using HttpResponseMessage response = await Bob.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/proposals/{Guid.NewGuid()}", new { inReturn, returnBy });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        Assert.Equal(HttpStatusCode.BadRequest, await WriteAsync(Bob, " "));
    }

    [Fact]
    public async Task Should_RefuseAndRecord_When_SomeoneElseLooksOrWrites()
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, id: proposal);

        using HttpResponseMessage read = await Carol.GetAsync($"/api/v1/exchanges/{RequestId}");
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await WriteAsync(Carol, "Hello"));
        Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync(Carol));
        Assert.Equal(HttpStatusCode.Forbidden, await AgreeAsync(Carol, proposal));
        Assert.Equal(HttpStatusCode.Forbidden, await CloseAsync(Carol, "No"));

        Assert.Equal("Arranging", await ExchangeStatusAsync());
        Assert.Single(Messages(await ExchangeAsync(Bob)));
        string connectionString = await WithAsync<ExchangesDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        Assert.Equal(
            Enumerable.Repeat("carol", 5), (await RefusalRecords.ReadAsync(connectionString)).Select(refused => refused.AccountId));
        using HttpResponseMessage visitor = await OpenVisitor().GetAsync($"/api/v1/exchanges/{RequestId}");
        Assert.Equal(HttpStatusCode.Unauthorized, visitor.StatusCode);
    }

    private async Task AgreeOnAsync(string inReturn)
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, inReturn, proposal);
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, proposal));
    }

    private Task<HttpStatusCode> WriteAsync(HttpClient client, string text, Guid? id = null) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/messages/{id ?? Guid.NewGuid()}", new { text }));

    private Task<HttpStatusCode> ProposeAsync(
        HttpClient client, string inReturn = "Nothing", Guid? id = null, Guid? exchange = null) =>
        StatusOfAsync(client.PutAsJsonAsync(
            $"/api/v1/exchanges/{exchange ?? RequestId}/proposals/{id ?? Guid.NewGuid()}", new { inReturn, returnBy = "2026-07-10" }));

    private Task<HttpStatusCode> AgreeAsync(HttpClient client, Guid proposal, Guid? exchange = null) =>
        StatusOfAsync(client.PostAsync($"/api/v1/exchanges/{exchange ?? RequestId}/proposals/{proposal}/acceptance", null));

    private Task<HttpStatusCode> CloseAsync(HttpClient client, string? reason, Guid? exchange = null) =>
        StatusOfAsync(client.PostAsJsonAsync($"/api/v1/exchanges/{exchange ?? RequestId}/closing", new { reason }));

    private static async Task<HttpStatusCode> StatusOfAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        return response.StatusCode;
    }

    private Task<JsonElement> ExchangeAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{RequestId}");

    private async Task<string?> ExchangeStatusAsync() => (await ExchangeAsync(Bob)).GetProperty("status").GetString();

    private static JsonElement[] Messages(JsonElement exchange) => [.. exchange.GetProperty("messages").EnumerateArray()];

    private async Task<bool> IsOfferedAsync() =>
        (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")).GetProperty("isAvailable").GetBoolean();
}
