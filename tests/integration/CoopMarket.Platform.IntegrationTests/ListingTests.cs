using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class ListingTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory =
        new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting(
                $"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}",
                sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}"));
            builder.UseTestAuthentication();
        });

    private readonly Guid _id = Guid.NewGuid();
    private HttpClient _alice = null!;
    private HttpClient _bob = null!;

    public async Task InitializeAsync()
    {
        _alice = await SignInAsync("alice", "Ally");
        _bob = await SignInAsync("bob", "Bobby");
    }

    public async Task DisposeAsync()
    {
        await WithDatabaseAsync(db => db.Database.EnsureDeletedAsync());
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Should_ShowTheListingAndItsPhotosToOtherMembers_When_Published()
    {
        Assert.Equal(HttpStatusCode.NoContent, await PublishAsync(_alice, photos: [Photo(SKColors.Red), Photo(SKColors.Blue)]));

        JsonElement listing = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Assert.Equal("Ladder", listing.GetProperty("title").GetString());
        Assert.Equal("Six metres", listing.GetProperty("description").GetString());
        Assert.Equal("Cork", listing.GetProperty("area").GetString());
        Assert.Equal("Ally", listing.GetProperty("memberName").GetString());
        Assert.True(listing.GetProperty("isAvailable").GetBoolean());
        Assert.False(listing.GetProperty("isYours").GetBoolean());
        Assert.DoesNotContain("latitude", listing.GetRawText(), StringComparison.OrdinalIgnoreCase);

        JsonElement[] photoIds = [.. listing.GetProperty("photoIds").EnumerateArray()];
        Assert.Equal(2, photoIds.Length);
        using HttpResponseMessage photo = await _bob.GetAsync($"/api/v1/listings/{_id}/photos/{photoIds[0].GetGuid()}");
        Assert.Equal("image/jpeg", photo.Content.Headers.ContentType?.MediaType);
        using SKBitmap first = SKBitmap.Decode(await photo.Content.ReadAsByteArrayAsync());
        Assert.True(first.GetPixel(5, 5).Red > 200, "Photos should keep their order.");

        // A photo opens only through its own listing.
        using HttpResponseMessage other = await _bob.GetAsync($"/api/v1/listings/{Guid.NewGuid()}/photos/{photoIds[0].GetGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task Should_StayOnTheProfile_When_MarkedUnavailable()
    {
        await PublishAsync(_alice);

        using HttpResponseMessage response =
            await _alice.PutAsJsonAsync($"/api/v1/listings/{_id}/availability", new { isAvailable = false });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Assert.True(listing.GetProperty("isYours").GetBoolean());
        JsonElement listings = await _bob.GetFromJsonAsync<JsonElement>(
            $"/api/v1/listings?memberId={listing.GetProperty("memberId").GetGuid()}");
        Assert.False(Assert.Single(listings.EnumerateArray()).GetProperty("isAvailable").GetBoolean());
    }

    [Fact]
    public async Task Should_DeleteThePhotosToo_When_TheOwnerDeletes()
    {
        await PublishAsync(_alice);

        using HttpResponseMessage first = await _alice.DeleteAsync($"/api/v1/listings/{_id}");
        using HttpResponseMessage second = await _alice.DeleteAsync($"/api/v1/listings/{_id}");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Equal(0, await WithDatabaseAsync(db => db.Photos.CountAsync()));
    }

    [Fact]
    public async Task Should_RefuseAndRecord_When_SomeoneElseChangesTheListing()
    {
        await PublishAsync(_alice);

        using HttpResponseMessage hidden =
            await _bob.PutAsJsonAsync($"/api/v1/listings/{_id}/availability", new { isAvailable = false });
        using HttpResponseMessage deleted = await _bob.DeleteAsync($"/api/v1/listings/{_id}");
        HttpStatusCode replaced = await PublishAsync(_bob, title: "Mine now");

        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, replaced);
        JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Assert.True(listing.GetProperty("isAvailable").GetBoolean());
        Assert.Equal("Ladder", listing.GetProperty("title").GetString());
        string connectionString = await WithDatabaseAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        Assert.Equal(["bob", "bob"], (await RefusalRecords.ReadAsync(connectionString)).Select(refused => refused.AccountId));
    }

    [Fact]
    public async Task Should_PublishOnce_When_TheFormIsSentTwice()
    {
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PublishAsync(_alice)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(1, await WithDatabaseAsync(db => db.Listings.CountAsync()));
        Assert.Equal(1, await WithDatabaseAsync(db => db.Photos.CountAsync()));
    }

    [Theory]
    [InlineData("title", " ", "Six metres", "Cork", 1)]
    [InlineData("description", "Ladder", null, "Cork", 1)]
    [InlineData("place", "Ladder", "Six metres", "1 Main Street", 1)]
    [InlineData("photos", "Ladder", "Six metres", "Cork", 0)]
    [InlineData("photos", "Ladder", "Six metres", "Cork", 6)]
    [InlineData("photos", "Ladder", "Six metres", "Cork", -1)] // not a photo
    public async Task Should_SayWhatToCorrect_When_AFieldIsWrong(
        string field, string? title, string? description, string? place, int photos)
    {
        byte[][] files = photos < 0 ? [[1, 2, 3]] : [.. Enumerable.Repeat(Photo(SKColors.Red), photos)];
        using HttpResponseMessage response = await SendAsync(_alice, title, description, place, files);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        Assert.Equal(0, await WithDatabaseAsync(db => db.Listings.CountAsync()));
    }

    [Theory]
    [InlineData("carol|api", HttpStatusCode.Forbidden)] // no profile
    [InlineData("alice|profile", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Should_RefuseToPublish_When_NotAMember(string? user, HttpStatusCode expected)
    {
        using HttpClient client = ClientFor(user);
        Assert.Equal(expected, await PublishAsync(client));
    }

    [Fact]
    public async Task Should_FindTheNearestFirst_When_AVisitorSearches()
    {
        await PublishAsync(_alice, title: "Far", place: "Dublin", id: Guid.NewGuid());
        await PublishAsync(_bob, title: "Close", place: "Cobh, Co. Cork", id: Guid.NewGuid());
        await PublishAsync(_alice, title: "Here", place: "Cork", id: Guid.NewGuid());
        await PublishAsync(_alice, title: "Here too", place: "Cork", id: Guid.NewGuid());
        await PublishAsync(_alice, title: "Hidden");
        await _alice.PutAsJsonAsync($"/api/v1/listings/{_id}/availability", new { isAvailable = false });
        using HttpClient visitor = ClientFor(null);

        JsonElement near = await visitor.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=cork&radiusKm=25");
        JsonElement all = await visitor.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=cork&radiusKm=500");

        Assert.Equal("Cork", near.GetProperty("place").GetString());
        Assert.False(near.GetProperty("hasMore").GetBoolean());
        Assert.Equal(
            ["Here too|Cork|0|Ally", "Here|Cork|0|Ally", "Close|Cobh, Co. Cork|14|Bobby"],
            near.GetProperty("listings").EnumerateArray().Select(Describe));
        Assert.Equal("Far|Dublin|218|Ally", Describe(all.GetProperty("listings").EnumerateArray().Last()));
        Assert.DoesNotContain("latitude", all.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("memberId", all.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // A visitor can also open what the search found.
        JsonElement first = near.GetProperty("listings")[0];
        string path = $"/api/v1/listings/{first.GetProperty("id").GetGuid()}";
        JsonElement listing = await visitor.GetFromJsonAsync<JsonElement>(path);
        Assert.False(listing.GetProperty("isYours").GetBoolean());
        using HttpResponseMessage photo = await visitor.GetAsync($"{path}/photos/{first.GetProperty("photoId").GetGuid()}");
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);

        static string Describe(JsonElement found) => string.Join('|',
            found.GetProperty("title"), found.GetProperty("area"), found.GetProperty("distanceKm"), found.GetProperty("memberName"));
    }

    [Fact]
    public async Task Should_ShowEveryListingOnce_When_ThereAreSeveralPages()
    {
        for (int i = 0; i < 25; i++)
            await PublishAsync(_alice, title: $"Item {i}", id: Guid.NewGuid());

        JsonElement first = await _bob.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=10");
        JsonElement second = await _bob.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=10&page=2");

        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.False(second.GetProperty("hasMore").GetBoolean());
        string?[] titles =
        [
            .. new[] { first, second }.SelectMany(page => page.GetProperty("listings").EnumerateArray())
                .Select(listing => listing.GetProperty("title").GetString())
        ];
        Assert.Equal(Enumerable.Range(0, 25).Reverse().Select(i => $"Item {i}"), titles);
    }

    [Theory]
    [InlineData("place", "place=Atlantis&radiusKm=25")]
    [InlineData("place", "radiusKm=25")]
    [InlineData("radiusKm", "place=Cork&radiusKm=501")]
    [InlineData("page", "place=Cork&radiusKm=25&page=0")]
    [InlineData("page", "place=Cork&radiusKm=25&page=200000000")]
    public async Task Should_SayWhatToCorrect_When_TheSearchIsWrong(string field, string query)
    {
        using HttpResponseMessage response = await _bob.GetAsync($"/api/v1/listings/nearby?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Fact]
    public async Task Should_KeepTheMembersListPrivate_When_AVisitorAsks()
    {
        using HttpClient visitor = ClientFor(null);
        using HttpResponseMessage response = await visitor.GetAsync($"/api/v1/listings?memberId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Should_ListThePlacesWithoutSignIn()
    {
        using HttpClient visitor = ClientFor(null);
        Assert.Contains("Mullingar, Co. Westmeath", (await visitor.GetFromJsonAsync<string[]>("/api/v1/places"))!);
    }

    private async Task<HttpStatusCode> PublishAsync(
        HttpClient client, string title = "Ladder", byte[][]? photos = null, string place = "cork", Guid? id = null)
    {
        using HttpResponseMessage response =
            await SendAsync(client, title, "Six metres", place, photos ?? [Photo(SKColors.Red)], id);
        return response.StatusCode;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string? title, string? description, string? place, byte[][] photos, Guid? id = null)
    {
        using var form = new MultipartFormDataContent();
        foreach ((string name, string? value) in new[] { ("title", title), ("description", description), ("place", place) })
            if (value is not null)
                form.Add(new StringContent(value), name);
        foreach (byte[] photo in photos)
            form.Add(new ByteArrayContent(photo), "photos", "photo.jpg");
        return await client.PutAsync($"/api/v1/listings/{id ?? _id}", form);
    }

    private static byte[] Photo(SKColor color)
    {
        using var bitmap = new SKBitmap(20, 10);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private async Task<HttpClient> SignInAsync(string account, string displayName)
    {
        HttpClient client = ClientFor(account + "|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private HttpClient ClientFor(string? user)
    {
        HttpClient client = _factory.CreateClient();
        if (user is not null)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private async Task<T> WithDatabaseAsync<T>(Func<SharingDbContext, Task<T>> action)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<SharingDbContext>());
    }
}
