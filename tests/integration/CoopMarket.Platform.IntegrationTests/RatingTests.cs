using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Buyers and sellers rate each other after an order, without a name.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class RatingTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    private static readonly string[] Names = ["Ally", "Bobby", "Bob Byrne", "Market farm"];

    private string AboutTheFarm => $"/api/v1/catalogue/sellers/{Farm}/Wholesaler/ratings";

    [Fact]
    public async Task Should_AskBothSides_And_PublishEachRatingOnce_When_AnOrderIsComplete()
    {
        Guid id = await OrderAsync(Carrots, 5), rating = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Conflict, await RateAsync(Bob, id, 4));
        await CompleteAsync(id);
        Assert.Single(await TitlesAsync(Bob, id), title => title.EndsWith("You can rate Market farm until 31 July", StringComparison.Ordinal));
        Assert.Single(await TitlesAsync(Alice, id), title => title.EndsWith("until 31 July", StringComparison.Ordinal));
        Assert.True((await OrderOfAsync(Bob, id)).GetProperty("canRate").GetBoolean());

        HttpStatusCode[] answers = await Task.WhenAll(
            Enumerable.Range(0, 3).Select(_ => RateAsync(Bob, id, 4, " Crunchy ", rating, "Delivery", "Goods", "Goods")));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(HttpStatusCode.Conflict, await RateAsync(Bob, id, 1, id: rating));
        Assert.Equal(HttpStatusCode.Conflict, await RateAsync(Bob, id, 4, "Crunchy", null, "Delivery", "Goods"));
        Assert.Equal(HttpStatusCode.NoContent, await RateAsync(Alice, id, 2));
        Assert.Equal(HttpStatusCode.NotFound, await RateAsync(Carol, id, 1));

        JsonElement own = await OrderOfAsync(Bob, id);
        Assert.False(own.GetProperty("canRate").GetBoolean());
        Assert.Equal("Crunchy", own.GetProperty("rating").GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, own.GetProperty("buyerRating").ValueKind);
        Assert.Equal(2m, (await OrderOfAsync(Alice, id)).GetProperty("buyerRating").GetProperty("average").GetDecimal());

        JsonElement shown = Assert.Single((await Bob.GetFromJsonAsync<JsonElement>(AboutTheFarm)).GetProperty("ratings").EnumerateArray());
        Assert.Equal(["Goods", "Delivery"], shown.GetProperty("topics").EnumerateArray().Select(topic => topic.GetString()));
        Assert.Equal(("Customer", "2026-07-01"), (shown.GetProperty("by").GetString(), shown.GetProperty("month").GetString()));
    }

    [Fact]
    public async Task Should_NeverRevealAName()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await CompleteAsync(id);
        await RateAsync(Bob, id, 1, "Soft");
        await RateAsync(Alice, id, 5, "Paid at once");
        Guid alice = await MemberIdAsync(Alice), bob = await MemberIdAsync(Bob);
        string number = (await OrderOfAsync(Bob, id)).GetProperty("number").GetInt64().ToString();

        foreach (string shown in new[]
                 {
                     await Carol.GetStringAsync(AboutTheFarm), await Carol.GetStringAsync($"/api/v1/members/{bob}/buyer-ratings"),
                     await ExportAsync(alice, "ratingsReceived"), await ExportAsync(bob, "ratingsReceived")
                 })
        {
            Assert.Matches("Soft|Paid at once", shown);
            Assert.DoesNotContain(id.ToString(), shown);
            Assert.DoesNotContain(alice.ToString(), shown);
            Assert.DoesNotContain(bob.ToString(), shown);
            Assert.DoesNotContain(number, shown);
            Assert.All(Names, name => Assert.DoesNotContain(name, shown));
        }

        Assert.Contains(number, await ExportAsync(bob, "ratingsGiven"));
        // It is apart from what people say about exchanges, and the seller's page doesn't lead to a person.
        Assert.Equal(
            JsonValueKind.Null, (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{bob}/reviews")).GetProperty("summary").ValueKind);
        Assert.Equal(0, (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{alice}/buyer-ratings")).GetProperty("ratings").GetArrayLength());
    }

    [Fact]
    public async Task Should_CountInTheSellersScore_And_InTheSearch()
    {
        foreach (int stars in new[] { 5, 4, 4 })
        {
            Guid id = await OrderAsync(Carrots, 5);
            await CompleteAsync(id);
            Assert.Equal(HttpStatusCode.NoContent, await RateAsync(Bob, id, stars));
        }

        JsonElement summary = (await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/catalogue/sellers/{Farm}/Wholesaler")).GetProperty("rating");
        Assert.Equal((3, 4.3m), (summary.GetProperty("count").GetInt32(), summary.GetProperty("average").GetDecimal()));
        Assert.Equal(["Carrots", "Parsnips"], (await SearchAsync("rating=4")).Order());
        Assert.Empty(await SearchAsync("rating=5"));
        Assert.Equal("Bread", (await SearchAsync("sort=rating"))[^1]);
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(
            Bob.GetAsync($"/api/v1/catalogue/sellers/{Guid.NewGuid()}/Wholesaler/ratings")));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Bob.GetAsync($"{AboutTheFarm}?page=0")));
    }

    [Fact]
    public async Task Should_NotAcceptARating_After30Days()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await CompleteAsync(id);
        Clock.Advance(new DateTimeOffset(2026, 7, 31, 22, 59, 0, TimeSpan.Zero) - Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, await RateAsync(Alice, id, 5));
        Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Conflict, await RateAsync(Bob, id, 5));
        Assert.False((await OrderOfAsync(Bob, id)).GetProperty("canRate").GetBoolean());
    }

    [Fact]
    public async Task Should_RefuseWhatDoesNotFit()
    {
        Guid id = await OrderAsync(Carrots, 5);
        Assert.Equal(["stars"], await ErrorsAsync(PutAsync(Bob, id, Guid.NewGuid(), 6, null)));
        Assert.Equal(["stars"], await ErrorsAsync(PutAsync(Bob, id, Guid.NewGuid(), null, null)));
        Assert.Equal(["text"], await ErrorsAsync(PutAsync(Bob, id, Guid.NewGuid(), 1, new string('x', 501))));
    }

    [Fact]
    public async Task Should_RemoveARating_When_AModeratorAgreesWithAReport_And_NotTellWhoWroteIt()
    {
        HttpClient moderator = SignInAs("mod", "Moderator");
        Guid id = await OrderAsync(Carrots, 5), rating = Guid.NewGuid();
        await CompleteAsync(id);
        await RateAsync(Bob, id, 1, "Lies", rating);
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(ReportAsync(Bob, rating)));
        using HttpResponseMessage received = await ReportAsync(Alice, rating);
        received.EnsureSuccessStatusCode();
        Guid found = (await received.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caseId").GetGuid();

        JsonElement shown = await moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/cases/{found}");
        Assert.Equal("Lies", shown.GetProperty("description").GetString());
        Assert.Equal("a rating of 1 out of 5 from July 2026", shown.GetProperty("case").GetProperty("title").GetString());
        Assert.Equal("Bobby", shown.GetProperty("case").GetProperty("memberName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, await CloseAsync("ListingRemoved"));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync("RatingRemoved"));

        JsonElement about = await Bob.GetFromJsonAsync<JsonElement>(AboutTheFarm);
        Assert.Equal((JsonValueKind.Null, 0), (about.GetProperty("summary").ValueKind, about.GetProperty("ratings").GetArrayLength()));
        Assert.True((await OrderOfAsync(Bob, id)).GetProperty("rating").GetProperty("isRemoved").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await RateAsync(Bob, id, 1));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(ReportAsync(Carol, rating)));

        string told = await Alice.GetStringAsync($"/api/v1/reports/cases/{found}") +
                      await ExportAsync<ModerationData>(await MemberIdAsync(Alice), "reportsSent");
        JsonElement alert = Assert.Single(await AlertsAsync(Alice), known => known.GetProperty("subjectId").GetGuid() == found);
        Assert.Equal(("ReportUpheld", JsonValueKind.Null), (alert.GetProperty("kind").GetString(), alert.GetProperty("actorName").ValueKind));
        Assert.Contains("RatingRemoved", told);
        Assert.DoesNotContain("Bobby", told);
        Assert.Contains(await AlertsAsync(Bob), known => known.GetProperty("kind").GetString() == "OwnRatingTakenDown");

        Task<HttpStatusCode> CloseAsync(string outcome) => StatusOfAsync(moderator.PostAsJsonAsync(
            $"/api/v1/moderation/cases/{found}/closing", new { outcome, note = "Not true", reportCount = 1 }));
    }

    [Fact]
    public async Task Should_DeleteRatingsAboutThem_And_KeepWhatTheyWrote_When_AMemberLeaves()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await CompleteAsync(id);
        await RateAsync(Bob, id, 4);
        await RateAsync(Alice, id, 5);
        await EraseAsync(Bob);
        Assert.True(await WithAsync<OrderingDbContext, bool>(async db => (await db.Ratings.SingleAsync()).IsByBuyer));
        await EraseAsync(Alice);
        Assert.False(await WithAsync<OrderingDbContext, bool>(db => db.Ratings.AnyAsync()));

        async Task EraseAsync(HttpClient client)
        {
            Guid member = await MemberIdAsync(client);
            await WithAsync<IOrderingDirectory, int>(async ordering =>
            {
                await ordering.EraseAsync(member, CancellationToken.None);
                return 0;
            });
        }
    }

    private async Task CompleteAsync(Guid id)
    {
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Processing" }));
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Dispatched", expectedOn = "2026-07-02" }));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{OrdersPath}/{id}/receipt", null)));
    }

    private static Task<HttpStatusCode> RateAsync(
        HttpClient client, Guid order, int stars, string? text = null, Guid? id = null, params string[] topics) =>
        StatusOfAsync(PutAsync(client, order, id ?? Guid.NewGuid(), stars, text, topics));

    private static Task<HttpResponseMessage> PutAsync(
        HttpClient client, Guid order, Guid id, int? stars, string? text, params string[] topics) =>
        client.PutAsJsonAsync($"{OrdersPath}/{order}/ratings/{id}", new { stars, text, topics });

    private static Task<HttpResponseMessage> ReportAsync(HttpClient client, Guid rating) => client.PutAsJsonAsync(
        $"/api/v1/reports/{Guid.NewGuid()}", new { subjectType = "Rating", subjectId = rating, reason = "Dishonest", details = "Not so" });

    private async Task<string[]> SearchAsync(string query) =>
    [
        .. (await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/catalogue/products?{query}")).GetProperty("products").EnumerateArray()
            .Select(product => product.GetProperty("name").GetString()!)
    ];
}
