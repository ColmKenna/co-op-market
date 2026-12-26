using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class RequestTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    [Fact]
    public async Task Should_TellTheOwnerAndListItForBoth_When_AMemberAsks()
    {
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob));

        JsonElement alert = Assert.Single(await AlertsAsync(Alice));
        Assert.Equal(("RequestReceived", RequestId, "Ladder", "Bobby"), Read(alert));
        Assert.Empty(await AlertsAsync(Bob));

        JsonElement made = Assert.Single(await RequestsAsync(Bob)), received = Assert.Single(await RequestsAsync(Alice));
        Assert.Equal((true, "Ally"), (made.GetProperty("isYours").GetBoolean(), made.GetProperty("memberName").GetString()));
        Assert.Equal((false, "Bobby"), (received.GetProperty("isYours").GetBoolean(), received.GetProperty("memberName").GetString()));
        Assert.Empty(await RequestsAsync(Carol));

        JsonElement request = await RequestAsync(Alice);
        Assert.Equal("Painting", request.GetProperty("purpose").GetString());
        Assert.Equal("Saturday", request.GetProperty("timing").GetString());
        Assert.Equal(
            TimeSpan.FromDays(7),
            request.GetProperty("expiresAtUtc").GetDateTimeOffset() - request.GetProperty("createdAtUtc").GetDateTimeOffset());
    }

    [Fact]
    public async Task Should_AskOnce_When_TheFormIsSentTwice()
    {
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AskAsync(Bob)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Single(await RequestsAsync(Bob));
        Assert.Single(await AlertsAsync(Alice));

        // Another request for the same thing has to wait until this one is answered.
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Bob, id: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Carol, id: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Carol, id: RequestId));
    }

    [Fact]
    public async Task Should_AskForNothing_When_TheListingIsNoLongerAvailable()
    {
        using HttpResponseMessage hidden =
            await Alice.PutAsJsonAsync($"/api/v1/listings/{ListingId}/availability", new { isAvailable = false });
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Bob));

        using HttpResponseMessage deleted = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync(Bob));

        Assert.Empty(await RequestsAsync(Bob));
        Assert.Empty(await AlertsAsync(Alice));
    }

    [Theory]
    [InlineData("purpose", " ", "Saturday", 7)]
    [InlineData("timing", "Painting", null, 7)]
    [InlineData("daysOpen", "Painting", "Saturday", 0)]
    [InlineData("daysOpen", "Painting", "Saturday", 31)]
    public async Task Should_SayWhatToCorrect(string field, string? purpose, string? timing, int daysOpen)
    {
        using HttpResponseMessage response = await Bob.PutAsJsonAsync(
            $"/api/v1/requests/{RequestId}", new { listingId = ListingId, purpose, timing, daysOpen });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Theory]
    [InlineData(true, "Accepted", "RequestAccepted")]
    [InlineData(false, "Declined", "RequestDeclined")]
    public async Task Should_TellTheSeeker_When_TheOwnerAnswers(bool accept, string status, string alert)
    {
        await AskAsync(Bob);

        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(Alice, accept));

        Assert.Equal((alert, RequestId, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Bob))));
        Assert.Equal(status, await StatusAsync());
        Assert.Equal(accept ? 1 : 0, (await RequestsAsync(Bob)).Length);
        JsonElement listing = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        Assert.True(listing.GetProperty("isAvailable").GetBoolean());

        // The first answer stands.
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(Alice, !accept));
        Assert.Equal(status, await StatusAsync());
    }

    [Fact]
    public async Task Should_CountOneAnswer_When_TwoArriveTogether()
    {
        await AskAsync(Bob);

        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => AnswerAsync(Alice, i % 2 == 0)));

        Assert.Equal([HttpStatusCode.NoContent, .. Enumerable.Repeat(HttpStatusCode.Conflict, 5)], answers.Order());
        Assert.Single(await AlertsAsync(Bob));
    }

    [Fact]
    public async Task Should_RefuseAndRecord_When_ItIsNotTheirs()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(Alice)); // her own listing
        await AskAsync(Bob);

        using HttpResponseMessage read = await Carol.GetAsync($"/api/v1/requests/{RequestId}");
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerAsync(Carol, accept: true));
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerAsync(Bob, accept: true));
        Assert.Equal(HttpStatusCode.Forbidden, await ExtendAsync(Alice));

        Assert.Equal("Open", await StatusAsync());
        string connectionString = await WithAsync<ExchangesDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        Assert.Equal(
            ["alice", "alice", "bob", "carol", "carol"],
            (await RefusalRecords.ReadAsync(connectionString)).Select(refused => refused.AccountId).Order());
    }

    [Fact]
    public async Task Should_NeedSignIn()
    {
        using HttpClient visitor = OpenVisitor();
        foreach (string address in new[] { "requests", $"requests/{RequestId}", "alerts", "alerts/unseen" })
        {
            using HttpResponseMessage response = await visitor.GetAsync($"/api/v1/{address}");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Should_HaveNothingYet_When_SomeoneHasJustJoined()
    {
        using HttpClient dan = OpenVisitor();
        dan.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "dan|api");

        Assert.Empty(await RequestsAsync(dan));
        Assert.Equal(0, await CountUnseenAsync(dan));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(dan));
    }

    [Fact]
    public async Task Should_RemindThenKeepOpenForAWeek_When_TheSeekerConfirms()
    {
        await AskAsync(Bob);
        Assert.Equal(HttpStatusCode.Conflict, await ExtendAsync(Bob)); // too early

        Clock.Advance(TimeSpan.FromDays(6));
        JsonElement reminder = Assert.Single(await WaitForAlertsAsync(Bob, "urgent"));
        Assert.Equal(("RequestExpiring", RequestId, "Ladder", null), Read(reminder));

        // It stays at the top after being seen, until something is done.
        await MarkSeenAsync(Bob, reminder);
        Assert.Single(await AlertsAsync(Bob, "urgent"));
        Assert.True((await RequestAsync(Bob)).GetProperty("canExtend").GetBoolean());
        Assert.False((await RequestAsync(Alice)).GetProperty("isYours").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await ExtendAsync(Bob));
        Assert.Equal(HttpStatusCode.Conflict, await ExtendAsync(Bob)); // one week, not two

        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Single(await AlertsAsync(Bob));
        JsonElement request = await RequestAsync(Bob);
        Assert.Equal(
            TimeSpan.FromDays(14),
            request.GetProperty("expiresAtUtc").GetDateTimeOffset() - request.GetProperty("createdAtUtc").GetDateTimeOffset());
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData(2, 2)]
    public async Task Should_CloseAndTellTheSeeker_When_NobodyAnswersInTime(int? daysOpen, int expected)
    {
        await AskAsync(Bob, daysOpen: daysOpen);
        Clock.Advance(TimeSpan.FromDays(expected) - TimeSpan.FromMinutes(30));
        Assert.Single(await WaitForAlertsAsync(Bob, "urgent"));
        Assert.Equal("Open", await StatusAsync());

        Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal("Expired", await StatusAsync());
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(Alice, accept: true));

        await WaitForAsync(async () => (await AlertsAsync(Bob)).Length == 2);
        Assert.Equal(("RequestExpired", RequestId, "Ladder", null), Read((await AlertsAsync(Bob))[0]));
        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob, id: Guid.NewGuid()));
    }

    [Fact]
    public async Task Should_TellOnlyThoseWaiting_When_TheListingChanges()
    {
        await AskAsync(Bob);
        await AskAsync(Carol, id: Guid.NewGuid());
        await AnswerAsync(Alice, accept: false); // Bob isn't waiting any more

        using HttpResponseMessage same = await SaveListingAsync("/details", keepPhoto: true);
        Assert.Equal(HttpStatusCode.NoContent, same.StatusCode);
        Assert.Empty(await AlertsAsync(Carol));

        using HttpResponseMessage changed = await SaveListingAsync("/details", "Short ladder", keepPhoto: true);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(("ListingChanged", ListingId, "Short ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Carol))));
        Assert.Single(await AlertsAsync(Bob));
    }

    [Fact]
    public async Task Should_CloseTheRequest_When_TheListingIsDeleted()
    {
        await AskAsync(Bob);

        using HttpResponseMessage deleted = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(("ListingRemoved", RequestId, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Bob))));
        Assert.Equal("ListingRemoved", await StatusAsync());
    }

    [Fact]
    public async Task Should_CountAlertsUntilTheirOwnerSeesThem()
    {
        await AskAsync(Bob);
        await AskAsync(Carol, id: Guid.NewGuid());
        JsonElement[] alerts = await AlertsAsync(Alice);
        Assert.Equal(["Caz", "Bobby"], alerts.Select(alert => alert.GetProperty("actorName").GetString()));
        Assert.Equal(2, await CountUnseenAsync(Alice));

        await MarkSeenAsync(Bob, alerts); // not his
        Assert.Equal(2, await CountUnseenAsync(Alice));

        await MarkSeenAsync(Alice, alerts[0]);
        Assert.Equal(1, await CountUnseenAsync(Alice));
        JsonElement unseen = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/alerts/unseen");
        Assert.Equal(1, unseen.GetProperty("count").GetInt32());
        Assert.Equal(
            ["Caz", "Bobby"],
            unseen.GetProperty("recent").EnumerateArray().Select(alert => alert.GetProperty("actorName").GetString()));
        Assert.Equal([true, false], (await AlertsAsync(Alice)).Select(alert => alert.GetProperty("isSeen").GetBoolean()));
    }

    [Fact]
    public async Task Should_ShowOlderAlertsOnTheNextPage()
    {
        Guid alice = await WithAsync<Api.Modules.Members.Data.MembersDbContext, Guid>(
            db => db.Members.Where(member => member.AccountId == "alice").Select(member => member.Id).SingleAsync());
        await WithAsync<AlertInbox, bool>(async inbox =>
        {
            for (int i = 0; i < AlertInbox.PageSize + 1; i++)
                await inbox.ReceiveAsync(NewAlert(alice, $"Alert {i}"), CancellationToken.None);
            return true;
        });

        JsonElement first = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/alerts");
        JsonElement second = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/alerts?page=2");

        Assert.Equal(AlertInbox.PageSize, first.GetProperty("alerts").GetArrayLength());
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.Equal("Alert 0", Assert.Single(second.GetProperty("alerts").EnumerateArray()).GetProperty("title").GetString());
        Assert.False(second.GetProperty("hasMore").GetBoolean());
        using HttpResponseMessage wrong = await Alice.GetAsync("/api/v1/alerts?page=0");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task Should_DeliverOnce_When_AnAlertWasLeftWaitingOrIsSentAgain()
    {
        await AskAsync(Bob);
        Guid alice = await WithAsync<ExchangesDbContext, Guid>(db => db.Requests.Select(request => request.SharerId).SingleAsync());
        OutgoingAlert waiting = NewAlert(alice, "Left behind");

        // As if the API stopped after saving, once before delivering and once before it noted the delivery.
        await WithAsync<AlertInbox, bool>(async inbox =>
        {
            await inbox.ReceiveAsync(waiting, CancellationToken.None);
            return true;
        });
        await WithAsync<ExchangesDbContext, int>(db =>
        {
            db.OutgoingAlerts.AddRange(waiting, NewAlert(alice, "Never delivered"));
            return db.SaveChangesAsync();
        });

        await WaitForAsync(async () => await WithAsync<ExchangesDbContext, int>(db => db.OutgoingAlerts.CountAsync()) == 0);
        Assert.Equal(
            ["Never delivered", "Left behind", "Ladder"],
            (await AlertsAsync(Alice)).Select(alert => alert.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Should_ShowRoughDistances_When_BothHaveALocation()
    {
        await AskAsync(Bob);
        Guid alice = (await RequestAsync(Bob)).GetProperty("memberId").GetGuid();
        Assert.All(await DistancesAsync(), distance => Assert.Null(distance));

        await SetAreaAsync(Bob, "Cork");
        Assert.All(await DistancesAsync(), distance => Assert.Null(distance));

        await SetAreaAsync(Alice, "Cobh, Co. Cork");
        int?[] distances = await DistancesAsync();
        Assert.InRange(distances[0]!.Value, 10, 20);
        Assert.All(distances, distance => Assert.Equal(distances[0], distance));

        // Nobody is a distance from themselves, and a visitor has no location.
        JsonElement own = await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        Assert.Equal(JsonValueKind.Null, own.GetProperty("distanceKm").ValueKind);
        using HttpClient visitor = OpenVisitor();
        JsonElement seen = await visitor.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("distanceKm").ValueKind);

        async Task<int?[]> DistancesAsync() =>
        [
            Distance(await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")),
            Distance(await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{alice}")),
            Distance(await RequestAsync(Bob)),
            Distance(await RequestAsync(Alice))
        ];

        static int? Distance(JsonElement answer) =>
            answer.GetProperty("distanceKm") is { ValueKind: JsonValueKind.Number } distance ? distance.GetInt32() : null;
    }

    [Fact]
    public async Task Should_PromptForALocationOnce_When_TheMemberHasNone()
    {
        await SetAreaAsync(Alice, "Cork");
        Assert.False(await PromptAsync(Alice));
        Assert.True(await PromptAsync(Bob));
        Assert.False(await PromptAsync(Bob));

        static async Task<bool> PromptAsync(HttpClient client)
        {
            using HttpResponseMessage response = await client.PostAsync("/api/v1/members/me/area-prompt", null);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("show").GetBoolean();
        }
    }

    private OutgoingAlert NewAlert(Guid memberId, string title) => new()
    {
        MemberId = memberId,
        Kind = AlertKind.RequestReceived,
        SubjectId = Guid.NewGuid(),
        Title = title,
        CreatedAtUtc = Clock.GetUtcNow()
    };
}
