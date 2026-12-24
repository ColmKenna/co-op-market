using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice gives away what Bob and Carol would like, so nothing comes back.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ProduceTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    protected override bool IsProduce => true;

    [Fact]
    public async Task Should_CompleteWithoutALoanAndCloseTheListing_When_BothConfirmTheCollection()
    {
        Guid waiting = Guid.NewGuid(), accepted = Guid.NewGuid();
        HttpClient dan = await SignInAsync("dan", "Danny");
        await AskAsync(Bob);
        await AskAsync(Carol, id: waiting);
        await AskAsync(dan, id: accepted);
        await AnswerAsync(Alice, accept: true);
        await AnswerAsync(Alice, accept: true, id: accepted);
        await HandOverAsync();

        JsonElement exchange = await ExchangeAsync(Bob);
        Assert.Equal("Completed", exchange.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, exchange.GetProperty("dueOn").ValueKind);
        Assert.Equal(("ProduceCollected", RequestId, "Ladder", "Bobby"), Read((await AlertsAsync(Alice))[0]));
        Assert.Empty((await Bob.GetFromJsonAsync<JsonElement>("/api/v1/loans")).EnumerateArray());
        Assert.Empty(await RequestsAsync(Bob));
        Assert.Equal(HttpStatusCode.Conflict, await CloseAsync(Bob, "Changed my mind"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/review", new { rating = 5, comment = "Delicious" })));

        Assert.False(await IsOfferedAsync());
        JsonElement closed = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/requests/{waiting}");
        Assert.Equal("ListingClosed", closed.GetProperty("status").GetString());
        Assert.Equal(("ListingClosed", waiting, "Ladder", "Ally"), Read((await AlertsAsync(Carol))[0]));

        // Alice had already said yes to Dan, so he can still collect some.
        Assert.Equal("Arranging", Assert.Single(await RequestsAsync(dan)).GetProperty("exchangeStatus").GetString());
        var terms = Guid.NewGuid();
        await ProposeAsync(dan, id: terms, exchange: accepted);
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, terms, accepted));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms, accepted));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(dan, terms, accepted));

        // Alice can offer what is left.
        using HttpResponseMessage offered =
            await Alice.PutAsJsonAsync($"/api/v1/listings/{ListingId}/availability", new { isAvailable = true });
        Assert.True(await IsOfferedAsync());
    }
}
