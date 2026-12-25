using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Bob borrowed Alice's ladder, and they review each other once it is back.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ReviewTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private Guid _aliceId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        _aliceId = (await RequestAsync(Bob)).GetProperty("memberId").GetGuid();
    }

    [Fact]
    public async Task Should_PublishOnTheProfileWithTheAuthorsName_When_TheExchangeHasCompleted()
    {
        await CompleteAsync();
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Bob, 4, " Lovely ladder "));

        JsonElement about = await ReviewsAsync(_aliceId);
        JsonElement review = Assert.Single(about.GetProperty("reviews").EnumerateArray());
        Assert.Equal(("Lovely ladder", 4, "Bobby"), ReadReview(review));
        Assert.Equal((1, 4.0), Summary(about.GetProperty("summary")));
        Assert.Equal(("ReviewReceived", RequestId, "Ladder", "Bobby"), Read((await AlertsAsync(Alice))[0]));
        Assert.Equal(4, (await ExchangeAsync(Bob)).GetProperty("yourReview").GetProperty("rating").GetInt32());
        Assert.Equal(4, (await ExchangeAsync(Alice)).GetProperty("theirReview").GetProperty("rating").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await ExchangeAsync(Alice)).GetProperty("yourReview").ValueKind);

        // Each reviews the other.
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Alice, 5, "Came back clean"));
        Guid bobId = (await RequestAsync(Alice)).GetProperty("memberId").GetGuid();
        Assert.Equal((1, 5.0), Summary((await ReviewsAsync(bobId)).GetProperty("summary")));
        Assert.Equal((1, 4.0), Summary((await ReviewsAsync(_aliceId)).GetProperty("summary")));
    }

    [Fact]
    public async Task Should_ChangeTheFirstReview_When_TheMemberWritesAgain()
    {
        await CompleteAsync();
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ReviewAsync(Bob, 4, "Good")));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        JsonElement first = Assert.Single((await ReviewsAsync(_aliceId)).GetProperty("reviews").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("editedAtUtc").ValueKind);

        await ReviewAsync(Bob, 2, "It wobbles");

        JsonElement about = await ReviewsAsync(_aliceId);
        JsonElement changed = Assert.Single(about.GetProperty("reviews").EnumerateArray());
        Assert.Equal(("It wobbles", 2, "Bobby"), ReadReview(changed));
        Assert.Equal(JsonValueKind.String, changed.GetProperty("editedAtUtc").ValueKind);
        Assert.Equal((1, 2.0), Summary(about.GetProperty("summary")));
        Assert.Single(await AlertsAsync(Alice), alert => alert.GetProperty("kind").GetString() == "ReviewReceived");
    }

    [Fact]
    public async Task Should_RefuseAReview_Until_TheExchangeHasCompleted()
    {
        Assert.Equal(HttpStatusCode.Conflict, await ReviewAsync(Bob, 5, "Great"));
        Guid terms = await AgreeOnAsync("Eggs");
        Assert.Equal(HttpStatusCode.Conflict, await ReviewAsync(Bob, 5, "Great"));
        await ConfirmAsync(Alice, terms);
        await ConfirmAsync(Bob, terms);
        Assert.Equal(HttpStatusCode.Conflict, await ReviewAsync(Bob, 5, "Great"));
        Assert.Empty((await ReviewsAsync(_aliceId)).GetProperty("reviews").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await ReviewsAsync(_aliceId)).GetProperty("summary").ValueKind);
    }

    [Fact]
    public async Task Should_RefuseAReview_When_TheExchangeWasCancelled()
    {
        await AgreeOnAsync("Eggs");
        await CloseAsync(Alice, "It broke");
        Assert.Equal(HttpStatusCode.Conflict, await ReviewAsync(Bob, 1, "Let me down"));
    }

    [Theory]
    [InlineData(null, "Good", "rating")]
    [InlineData(0, "Good", "rating")]
    [InlineData(6, "Good", "rating")]
    [InlineData(5, " ", "comment")]
    public async Task Should_SayWhatToCorrect(int? rating, string comment, string field)
    {
        await CompleteAsync();
        using HttpResponseMessage response = await Bob.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/review", new { rating, comment });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Fact]
    public async Task Should_KeepOutOthersAndShowVisitorsOnlyTheSummary()
    {
        await CompleteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await ReviewAsync(Carol, 5, "Me too"));
        await ReviewAsync(Bob, 4, "Lovely ladder");

        HttpClient visitor = OpenVisitor();
        using HttpResponseMessage refused = await visitor.GetAsync($"/api/v1/members/{_aliceId}/reviews");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        JsonElement listing = await visitor.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        JsonElement nearby = await visitor.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=10");
        Assert.Equal((1, 4.0), Summary(listing.GetProperty("reviews")));
        Assert.Equal((1, 4.0), Summary(Assert.Single(nearby.GetProperty("listings").EnumerateArray()).GetProperty("reviews")));
        Assert.DoesNotContain("Lovely", listing.GetRawText() + nearby.GetRawText());

        // Whoever is asked for something sees how the other member was reviewed.
        await ReviewAsync(Alice, 3, "Late");
        Assert.Equal((1, 3.0), Summary((await RequestAsync(Alice)).GetProperty("reviews")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task Should_RejectOutOfRangePage_When_ListingReviews(int page)
    {
        using HttpResponseMessage response = await Carol.GetAsync($"/api/v1/members/{_aliceId}/reviews?page={page}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Equal(["page"], errors.EnumerateObject().Select(error => error.Name));
        Assert.Equal(
            ["Choose a page from 1 to 1000."],
            errors.GetProperty("page").EnumerateArray().Select(message => message.GetString()));
    }

    private async Task CompleteAsync()
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));
    }

    private Task<HttpStatusCode> ReviewAsync(HttpClient client, int rating, string comment) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/review", new { rating, comment }));

    private Task<JsonElement> ReviewsAsync(Guid memberId) =>
        Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{memberId}/reviews");

    private static (string?, int, string?) ReadReview(JsonElement review) => (
        review.GetProperty("comment").GetString(), review.GetProperty("rating").GetInt32(),
        review.GetProperty("authorName").GetString());

    private static (int, double) Summary(JsonElement summary) =>
        (summary.GetProperty("count").GetInt32(), summary.GetProperty("average").GetDouble());
}
