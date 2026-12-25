using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice and Bob arrange how her ladder gets to him.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class HandoverPlanTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
    }

    [Fact]
    public async Task Should_RecordThePlanForBoth_When_TheOtherAccepts()
    {
        var plan = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await PlanAsync(Bob, plan));
        Assert.Equal(HttpStatusCode.NoContent, await PlanAsync(Bob, plan));

        Assert.Single(await AlertsAsync(Alice), alert => Read(alert) == ("HandoverPlanned", RequestId, "Ladder", "Bobby"));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Bob, plan)); // it is his own
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent], [await AcceptAsync(Alice, plan), await AcceptAsync(Alice, plan)]);

        foreach (HttpClient client in new[] { Alice, Bob })
        {
            JsonElement seen = await FindPlanAsync(client);
            Assert.Equal(("Collect", "2026-07-02", "18:30:00", "The shed", true), (
                seen.GetProperty("method").GetString(), seen.GetProperty("day").GetString(), seen.GetProperty("time").GetString(),
                seen.GetProperty("place").GetString(), seen.GetProperty("isAgreed").GetBoolean()));
            Assert.Equal(client == Bob, seen.GetProperty("isYours").GetBoolean());
        }

        Assert.Single(await AlertsAsync(Bob), alert => Read(alert) == ("HandoverPlanAgreed", RequestId, "Ladder", "Ally"));
    }

    [Fact]
    public async Task Should_TellTheOtherAndAskAgain_When_EitherChangesAnAgreedPlan()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        await PlanAsync(Bob, first);
        await AcceptAsync(Alice, first);

        Assert.Equal(HttpStatusCode.NoContent, await PlanAsync(Alice, second, "Meet", "The library"));

        Assert.Contains(("HandoverPlanned", RequestId, "Ladder", "Ally"), (await AlertsAsync(Bob)).Select(Read));
        JsonElement seen = await FindPlanAsync(Bob);
        Assert.Equal(("Meet", "The library", false), (
            seen.GetProperty("method").GetString(), seen.GetProperty("place").GetString(), seen.GetProperty("isAgreed").GetBoolean()));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Alice, first));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Bob, first)); // he never saw the change
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, second));
    }

    [Fact]
    public async Task Should_KeepOutOthers_And_StopOnceItChangedHands()
    {
        var plan = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, await PlanAsync(Carol, plan));
        await PlanAsync(Bob, plan);
        Assert.Equal(HttpStatusCode.Forbidden, await AcceptAsync(Carol, plan));

        Guid terms = Guid.NewGuid();
        await ProposeAsync(Bob, id: terms);
        await AgreeAsync(Alice, terms);
        await ConfirmAsync(Alice, terms);
        await ConfirmAsync(Bob, terms);

        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Alice, plan));
        Assert.Equal(HttpStatusCode.Conflict, await PlanAsync(Alice, Guid.NewGuid()));
        Assert.Equal("The shed", (await FindPlanAsync(Alice)).GetProperty("place").GetString());
    }

    [Fact]
    public async Task Should_SayWhatToCorrect()
    {
        Assert.Equal(["day", "method", "place", "time"], await ErrorsAsync(TryPlanAsync(Bob, new { method = "Post", day = "2026-06-30", time = "25:00", place = " " })));
        Assert.Equal(["day", "method", "place", "time"], await ErrorsAsync(TryPlanAsync(Bob, new { place = new string('x', 201) })));
        Assert.Equal(JsonValueKind.Null, (await FindPlanAsync(Bob)).ValueKind);
    }

    private async Task<JsonElement> FindPlanAsync(HttpClient client) => (await ExchangeAsync(client)).GetProperty("handoverPlan");

    private Task<HttpStatusCode> PlanAsync(HttpClient client, Guid id, string method = "Collect", string place = " The shed ") =>
        StatusOfAsync(TryPlanAsync(client, new { method, day = "2026-07-02", time = "18:30", place }, id));

    private Task<HttpResponseMessage> TryPlanAsync(HttpClient client, object plan, Guid? id = null) =>
        client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/handover-plans/{id ?? Guid.NewGuid()}", plan);

    private Task<HttpStatusCode> AcceptAsync(HttpClient client, Guid id) =>
        StatusOfAsync(client.PostAsync($"/api/v1/exchanges/{RequestId}/handover-plans/{id}/acceptance", null));
}
