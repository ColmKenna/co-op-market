using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice lends a ladder. Bob and Carol would like it.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMilliseconds(1) // so that later alerts are newer
    };

    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;
    private readonly Guid _listing = Guid.NewGuid();
    private readonly Guid _request = Guid.NewGuid();
    private HttpClient _alice = null!;
    private HttpClient _bob = null!;
    private HttpClient _carol = null!;

    public RequestTests(SqlServerFixture sqlServer) =>
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting(
                $"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}",
                sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}"));
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(_clock));
        });

    public async Task InitializeAsync()
    {
        _alice = await SignInAsync("alice", "Ally");
        _bob = await SignInAsync("bob", "Bobby");
        _carol = await SignInAsync("carol", "Caz");
        using HttpResponseMessage response = await SaveListingAsync("");
        response.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        await WithAsync<ExchangesDbContext, bool>(db => db.Database.EnsureDeletedAsync());
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Should_TellTheOwnerAndListItForBoth_When_AMemberAsks()
    {
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(_bob));

        JsonElement alert = Assert.Single(await AlertsAsync(_alice));
        Assert.Equal(("RequestReceived", _request, "Ladder", "Bobby"), Read(alert));
        Assert.Empty(await AlertsAsync(_bob));

        JsonElement made = Assert.Single(await RequestsAsync(_bob)), received = Assert.Single(await RequestsAsync(_alice));
        Assert.Equal((true, "Ally"), (made.GetProperty("isYours").GetBoolean(), made.GetProperty("memberName").GetString()));
        Assert.Equal((false, "Bobby"), (received.GetProperty("isYours").GetBoolean(), received.GetProperty("memberName").GetString()));
        Assert.Empty(await RequestsAsync(_carol));

        JsonElement request = await RequestAsync(_alice);
        Assert.Equal("Painting", request.GetProperty("purpose").GetString());
        Assert.Equal("Saturday", request.GetProperty("timing").GetString());
        Assert.Equal(
            TimeSpan.FromDays(7),
            request.GetProperty("expiresAtUtc").GetDateTimeOffset() - request.GetProperty("createdAtUtc").GetDateTimeOffset());
    }

    [Fact]
    public async Task Should_AskOnce_When_TheFormIsSentTwice()
    {
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AskAsync(_bob)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Single(await RequestsAsync(_bob));
        Assert.Single(await AlertsAsync(_alice));

        // Another request for the same thing has to wait until this one is answered.
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(_bob, id: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(_carol, id: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(_carol, id: _request));
    }

    [Fact]
    public async Task Should_AskForNothing_When_TheListingIsNoLongerAvailable()
    {
        using HttpResponseMessage hidden =
            await _alice.PutAsJsonAsync($"/api/v1/listings/{_listing}/availability", new { isAvailable = false });
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(_bob));

        using HttpResponseMessage deleted = await _alice.DeleteAsync($"/api/v1/listings/{_listing}");
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync(_bob));

        Assert.Empty(await RequestsAsync(_bob));
        Assert.Empty(await AlertsAsync(_alice));
    }

    [Theory]
    [InlineData("purpose", " ", "Saturday", 7)]
    [InlineData("timing", "Painting", null, 7)]
    [InlineData("daysOpen", "Painting", "Saturday", 0)]
    [InlineData("daysOpen", "Painting", "Saturday", 31)]
    public async Task Should_SayWhatToCorrect(string field, string? purpose, string? timing, int daysOpen)
    {
        using HttpResponseMessage response = await _bob.PutAsJsonAsync(
            $"/api/v1/requests/{_request}", new { listingId = _listing, purpose, timing, daysOpen });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Theory]
    [InlineData(true, "Accepted", "RequestAccepted")]
    [InlineData(false, "Declined", "RequestDeclined")]
    public async Task Should_TellTheSeeker_When_TheOwnerAnswers(bool accept, string status, string alert)
    {
        await AskAsync(_bob);

        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(_alice, accept));

        Assert.Equal((alert, _request, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(_bob))));
        Assert.Equal(status, await StatusAsync());
        Assert.Equal(accept ? 1 : 0, (await RequestsAsync(_bob)).Length);
        JsonElement listing = await _carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_listing}");
        Assert.True(listing.GetProperty("isAvailable").GetBoolean());

        // The first answer stands.
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(_alice, !accept));
        Assert.Equal(status, await StatusAsync());
    }

    [Fact]
    public async Task Should_CountOneAnswer_When_TwoArriveTogether()
    {
        await AskAsync(_bob);

        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => AnswerAsync(_alice, i % 2 == 0)));

        Assert.Single(answers, HttpStatusCode.NoContent);
        Assert.Equal(5, answers.Count(answer => answer == HttpStatusCode.Conflict));
        Assert.Single(await AlertsAsync(_bob));
    }

    [Fact]
    public async Task Should_RefuseAndRecord_When_ItIsNotTheirs()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(_alice)); // her own listing
        await AskAsync(_bob);

        using HttpResponseMessage read = await _carol.GetAsync($"/api/v1/requests/{_request}");
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerAsync(_carol, accept: true));
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerAsync(_bob, accept: true));
        Assert.Equal(HttpStatusCode.Forbidden, await ExtendAsync(_alice));

        Assert.Equal("Open", await StatusAsync());
        string connectionString = await WithAsync<ExchangesDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        Assert.Equal(
            ["alice", "alice", "bob", "carol", "carol"],
            (await RefusalRecords.ReadAsync(connectionString)).Select(refused => refused.AccountId).Order());
    }

    [Fact]
    public async Task Should_NeedSignIn()
    {
        using HttpClient visitor = _factory.CreateClient();
        foreach (string address in new[] { "requests", $"requests/{_request}", "alerts", "alerts/unseen" })
        {
            using HttpResponseMessage response = await visitor.GetAsync($"/api/v1/{address}");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Should_HaveNothingYet_When_SomeoneHasJustJoined()
    {
        using HttpClient dan = _factory.CreateClient();
        dan.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "dan|api");

        Assert.Empty(await RequestsAsync(dan));
        Assert.Equal(0, await CountUnseenAsync(dan));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(dan));
    }

    [Fact]
    public async Task Should_RemindThenKeepOpenForAWeek_When_TheSeekerConfirms()
    {
        await AskAsync(_bob);
        Assert.Equal(HttpStatusCode.Conflict, await ExtendAsync(_bob)); // too early

        _clock.Advance(TimeSpan.FromDays(6));
        JsonElement reminder = Assert.Single(await WaitForAlertsAsync(_bob, "urgent"));
        Assert.Equal(("RequestExpiring", _request, "Ladder", null), Read(reminder));

        // It stays at the top after being seen, until something is done.
        await MarkSeenAsync(_bob, reminder);
        Assert.Single(await AlertsAsync(_bob, "urgent"));
        Assert.True((await RequestAsync(_bob)).GetProperty("canExtend").GetBoolean());
        Assert.False((await RequestAsync(_alice)).GetProperty("isYours").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await ExtendAsync(_bob));
        Assert.Equal(HttpStatusCode.Conflict, await ExtendAsync(_bob)); // one week, not two

        Assert.Empty(await AlertsAsync(_bob, "urgent"));
        Assert.Single(await AlertsAsync(_bob));
        JsonElement request = await RequestAsync(_bob);
        Assert.Equal(
            TimeSpan.FromDays(14),
            request.GetProperty("expiresAtUtc").GetDateTimeOffset() - request.GetProperty("createdAtUtc").GetDateTimeOffset());
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData(2, 2)]
    public async Task Should_CloseAndTellTheSeeker_When_NobodyAnswersInTime(int? daysOpen, int expected)
    {
        await AskAsync(_bob, daysOpen: daysOpen);
        _clock.Advance(TimeSpan.FromDays(expected) - TimeSpan.FromMinutes(30));
        Assert.Single(await WaitForAlertsAsync(_bob, "urgent"));
        Assert.Equal("Open", await StatusAsync());

        _clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal("Expired", await StatusAsync());
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(_alice, accept: true));

        await WaitForAsync(async () => (await AlertsAsync(_bob)).Length == 2);
        Assert.Equal(("RequestExpired", _request, "Ladder", null), Read((await AlertsAsync(_bob))[0]));
        Assert.Empty(await AlertsAsync(_bob, "urgent"));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(_bob, id: Guid.NewGuid()));
    }

    [Fact]
    public async Task Should_TellOnlyThoseWaiting_When_TheListingChanges()
    {
        await AskAsync(_bob);
        await AskAsync(_carol, id: Guid.NewGuid());
        await AnswerAsync(_alice, accept: false); // Bob isn't waiting any more

        using HttpResponseMessage same = await SaveListingAsync("/details", keepPhoto: true);
        Assert.Equal(HttpStatusCode.NoContent, same.StatusCode);
        Assert.Empty(await AlertsAsync(_carol));

        using HttpResponseMessage changed = await SaveListingAsync("/details", "Short ladder", keepPhoto: true);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(("ListingChanged", _listing, "Short ladder", "Ally"), Read(Assert.Single(await AlertsAsync(_carol))));
        Assert.Single(await AlertsAsync(_bob));
    }

    [Fact]
    public async Task Should_CloseTheRequest_When_TheListingIsDeleted()
    {
        await AskAsync(_bob);

        using HttpResponseMessage deleted = await _alice.DeleteAsync($"/api/v1/listings/{_listing}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(("ListingRemoved", _request, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(_bob))));
        Assert.Equal("ListingRemoved", await StatusAsync());
    }

    [Fact]
    public async Task Should_CountAlertsUntilTheirOwnerSeesThem()
    {
        await AskAsync(_bob);
        await AskAsync(_carol, id: Guid.NewGuid());
        JsonElement[] alerts = await AlertsAsync(_alice);
        Assert.Equal(["Caz", "Bobby"], alerts.Select(alert => alert.GetProperty("actorName").GetString()));
        Assert.Equal(2, await CountUnseenAsync(_alice));

        await MarkSeenAsync(_bob, alerts); // not his
        Assert.Equal(2, await CountUnseenAsync(_alice));

        await MarkSeenAsync(_alice, alerts[0]);
        Assert.Equal(1, await CountUnseenAsync(_alice));
        Assert.Equal([true, false], (await AlertsAsync(_alice)).Select(alert => alert.GetProperty("isSeen").GetBoolean()));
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

        JsonElement first = await _alice.GetFromJsonAsync<JsonElement>("/api/v1/alerts");
        JsonElement second = await _alice.GetFromJsonAsync<JsonElement>("/api/v1/alerts?page=2");

        Assert.Equal(AlertInbox.PageSize, first.GetProperty("alerts").GetArrayLength());
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.Equal("Alert 0", Assert.Single(second.GetProperty("alerts").EnumerateArray()).GetProperty("title").GetString());
        Assert.False(second.GetProperty("hasMore").GetBoolean());
        using HttpResponseMessage wrong = await _alice.GetAsync("/api/v1/alerts?page=0");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task Should_DeliverOnce_When_AnAlertWasLeftWaitingOrIsSentAgain()
    {
        await AskAsync(_bob);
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
            (await AlertsAsync(_alice)).Select(alert => alert.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Should_ShowRoughDistances_When_BothHaveALocation()
    {
        await AskAsync(_bob);
        Guid alice = (await RequestAsync(_bob)).GetProperty("memberId").GetGuid();
        Assert.All(await DistancesAsync(), distance => Assert.Null(distance));

        await SetAreaAsync(_bob, "Cork");
        Assert.All(await DistancesAsync(), distance => Assert.Null(distance));

        await SetAreaAsync(_alice, "Cobh, Co. Cork");
        int?[] distances = await DistancesAsync();
        Assert.InRange(distances[0]!.Value, 10, 20);
        Assert.All(distances, distance => Assert.Equal(distances[0], distance));

        // Nobody is a distance from themselves, and a visitor has no location.
        JsonElement own = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_listing}");
        Assert.Equal(JsonValueKind.Null, own.GetProperty("distanceKm").ValueKind);
        using HttpClient visitor = _factory.CreateClient();
        JsonElement seen = await visitor.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_listing}");
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("distanceKm").ValueKind);

        async Task<int?[]> DistancesAsync() =>
        [
            Distance(await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_listing}")),
            Distance(await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{alice}")),
            Distance(await RequestAsync(_bob)),
            Distance(await RequestAsync(_alice))
        ];

        static int? Distance(JsonElement answer) =>
            answer.GetProperty("distanceKm") is { ValueKind: JsonValueKind.Number } distance ? distance.GetInt32() : null;
    }

    [Fact]
    public async Task Should_PromptForALocationOnce_When_TheMemberHasNone()
    {
        await SetAreaAsync(_alice, "Cork");
        Assert.False(await PromptAsync(_alice));
        Assert.True(await PromptAsync(_bob));
        Assert.False(await PromptAsync(_bob));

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
        CreatedAtUtc = _clock.GetUtcNow()
    };

    private static (string?, Guid, string?, string?) Read(JsonElement alert) => (
        alert.GetProperty("kind").GetString(), alert.GetProperty("subjectId").GetGuid(),
        alert.GetProperty("title").GetString(), alert.GetProperty("actorName").GetString());

    private async Task<HttpStatusCode> AskAsync(HttpClient client, Guid? id = null, int? daysOpen = null)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync(
            $"/api/v1/requests/{id ?? _request}", new { listingId = _listing, purpose = " Painting ", timing = "Saturday", daysOpen });
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> AnswerAsync(HttpClient client, bool accept)
    {
        using HttpResponseMessage response =
            await client.PutAsJsonAsync($"/api/v1/requests/{_request}/answer", new { accept });
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> ExtendAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PostAsync($"/api/v1/requests/{_request}/extension", null);
        return response.StatusCode;
    }

    private Task<JsonElement> RequestAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/requests/{_request}");

    private async Task<string?> StatusAsync() => (await RequestAsync(_bob)).GetProperty("status").GetString();

    private static async Task<JsonElement[]> RequestsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/requests")).EnumerateArray()];

    private static async Task<JsonElement[]> AlertsAsync(HttpClient client, string list = "alerts") =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts")).GetProperty(list).EnumerateArray()];

    private static async Task<int> CountUnseenAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts/unseen")).GetProperty("count").GetInt32();

    private static async Task MarkSeenAsync(HttpClient client, params JsonElement[] alerts)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/alerts/seen", new { ids = alerts.Select(alert => alert.GetProperty("id").GetGuid()) });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task SetAreaAsync(HttpClient client, string place)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me/area", new { place });
        response.EnsureSuccessStatusCode();
    }

    private async Task<JsonElement[]> WaitForAlertsAsync(HttpClient client, string list)
    {
        await WaitForAsync(async () => (await AlertsAsync(client, list)).Length > 0);
        return await AlertsAsync(client, list);
    }

    /// <summary>Lets the job that runs every minute do its work.</summary>
    private async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (await condition())
                return;
            _clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(250);
        }

        Assert.Fail("The job didn't do its work.");
    }

    private async Task<HttpResponseMessage> SaveListingAsync(string address, string title = "Ladder", bool keepPhoto = false)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(title), "title" },
            { new StringContent("Six metres"), "description" },
            { new StringContent("Cork"), "place" }
        };
        if (keepPhoto)
        {
            JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_listing}");
            form.Add(new StringContent(listing.GetProperty("photoIds")[0].GetGuid().ToString()), "keepPhotos");
        }
        else
        {
            using var bitmap = new SKBitmap(20, 10);
            using SKData photo = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            form.Add(new ByteArrayContent(photo.ToArray()), "photos", "photo.png");
        }

        return await _alice.PutAsync($"/api/v1/listings/{_listing}{address}", form);
    }

    private async Task<HttpClient> SignInAsync(string account, string displayName)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, account + "|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private async Task<TResult> WithAsync<TService, TResult>(Func<TService, Task<TResult>> action) where TService : notnull
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
