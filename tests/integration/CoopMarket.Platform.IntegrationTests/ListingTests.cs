using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class ListingTests : IAsyncLifetime
{
    /// <summary>Half past eleven at night in Greenwich, and already the next day, 2 July, in Ireland.</summary>
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMilliseconds(1) // so that later listings are newer
    };

    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public ListingTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting(
                $"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}",
                _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services => services
                .AddSingleton<TimeProvider>(Clock)
                .AddSingleton<SqlCaptureLoggerProvider>()
                .AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<SqlCaptureLoggerProvider>()));
        });
    }

    private SqlCaptureLoggerProvider SqlLog => _factory.Services.GetRequiredService<SqlCaptureLoggerProvider>();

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
        await _factory.DisposeAsync();
        await using var db = new SharingDbContext(
            new DbContextOptionsBuilder<SharingDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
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
    public async Task Should_CachePhotosImmutablyAndRevalidateWithETag_When_Requested()
    {
        Assert.Equal(HttpStatusCode.NoContent, await PublishAsync(_alice, photos: [Photo(SKColors.Red)]));
        Guid photoId = Assert.Single(await PhotoIdsAsync());
        string path = $"/api/v1/listings/{_id}/photos/{photoId}";
        string expectedETag = $"\"{photoId:N}\"";
        using HttpClient visitor = ClientFor(null);

        using HttpResponseMessage first = await visitor.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("image/jpeg", first.Content.Headers.ContentType?.MediaType);
        Assert.Equal("max-age=86400, private", first.Headers.CacheControl?.ToString());
        Assert.Equal(expectedETag, first.Headers.ETag?.ToString());
        Assert.NotEmpty(await first.Content.ReadAsByteArrayAsync());

        using var conditional = new HttpRequestMessage(HttpMethod.Get, path);
        conditional.Headers.TryAddWithoutValidation("If-None-Match", expectedETag);
        using HttpResponseMessage notModified = await visitor.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal("max-age=86400, private", notModified.Headers.CacheControl?.ToString());
        Assert.Equal(expectedETag, notModified.Headers.ETag?.ToString());
        Assert.Empty(await notModified.Content.ReadAsByteArrayAsync());

        using var mismatched = new HttpRequestMessage(HttpMethod.Get, path);
        mismatched.Headers.TryAddWithoutValidation("If-None-Match", "\"00000000000000000000000000000000\"");
        using HttpResponseMessage refreshed = await visitor.SendAsync(mismatched);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(expectedETag, refreshed.Headers.ETag?.ToString());
        Assert.NotEmpty(await refreshed.Content.ReadAsByteArrayAsync());

        // Missing photos never receive cache headers, even when If-None-Match matches the requested ID.
        Guid missingId = Guid.NewGuid();
        using var missingRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/listings/{_id}/photos/{missingId}");
        missingRequest.Headers.TryAddWithoutValidation("If-None-Match", $"\"{missingId:N}\"");
        using HttpResponseMessage missing = await visitor.SendAsync(missingRequest);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Null(missing.Headers.CacheControl);
        Assert.Null(missing.Headers.ETag);

        // Deleting the listing removes the photo, so conditional requests return 404 instead of 304.
        using HttpResponseMessage deleted = await _alice.DeleteAsync($"/api/v1/listings/{_id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var afterDeleteRequest = new HttpRequestMessage(HttpMethod.Get, path);
        afterDeleteRequest.Headers.TryAddWithoutValidation("If-None-Match", expectedETag);
        using HttpResponseMessage afterDelete = await visitor.SendAsync(afterDeleteRequest);
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
        Assert.Null(afterDelete.Headers.CacheControl);
        Assert.Null(afterDelete.Headers.ETag);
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
        Assert.False(listings.GetProperty("hasMore").GetBoolean());
        Assert.False(Assert.Single(listings.GetProperty("listings").EnumerateArray()).GetProperty("isAvailable").GetBoolean());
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
        using HttpResponseMessage edited = await EditAsync(_bob, title: "Mine now", keep: await PhotoIdsAsync());

        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, replaced);
        Assert.Equal(HttpStatusCode.Forbidden, edited.StatusCode);
        JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Assert.True(listing.GetProperty("isAvailable").GetBoolean());
        Assert.Equal("Ladder", listing.GetProperty("title").GetString());
        string connectionString = await WithDatabaseAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        Assert.Equal(["bob", "bob", "bob"], (await RefusalRecords.ReadAsync(connectionString)).Select(refused => refused.AccountId));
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

    [Theory]
    [InlineData("2026-07-01", false)]
    [InlineData("2026-07-02", true)]
    [InlineData("2027-07-02", true)]
    [InlineData("2027-07-03", false)]
    [InlineData("02/07/2026", false)]
    [InlineData("", false)]
    public async Task Should_AcceptProduceThatIsStillGood(string useBy, bool accepted)
    {
        using HttpResponseMessage response = await PublishProduceAsync(useBy);

        if (accepted)
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            return;
        }

        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["useBy"], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Fact]
    public async Task Should_HideProduceFromTheSearch_When_ItsDateHasPassed()
    {
        (await PublishProduceAsync("2026-07-02")).Dispose();
        await PublishAsync(_alice, id: Guid.NewGuid());
        using HttpClient visitor = ClientFor(null);

        JsonElement found = Assert.Single(await SearchAsync(visitor, "&kind=Produce"));
        Assert.Equal("Produce", found.GetProperty("kind").GetString());
        Assert.Equal("3 kg", found.GetProperty("quantity").GetString());
        Assert.Equal("2026-07-02", found.GetProperty("useBy").GetString());
        Assert.Equal("Ladder", Assert.Single(await SearchAsync(visitor, "&kind=Item")).GetProperty("title").GetString());
        Assert.Equal(2, (await SearchAsync(visitor, "")).Length);

        try
        {
            Clock.SetUtcNow(Clock.GetUtcNow().AddDays(1));

            Assert.Equal("Ladder", Assert.Single(await SearchAsync(visitor, "")).GetProperty("title").GetString());
            JsonElement listing = await visitor.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
            Assert.True(listing.GetProperty("hasExpired").GetBoolean());
            JsonElement onProfile = await _bob.GetFromJsonAsync<JsonElement>(
                $"/api/v1/listings?memberId={listing.GetProperty("memberId").GetGuid()}");
            Assert.Equal([false, true], onProfile.GetProperty("listings").EnumerateArray().Select(x => x.GetProperty("hasExpired").GetBoolean()).Order());
        }
        finally
        {
            Clock.AdjustTime(Clock.GetUtcNow().AddDays(-1));
        }
    }

    [Fact]
    public async Task Should_FindTimeOrSkillsNearbyUntilTheOwnerWithdrawsTheOffer()
    {
        using HttpResponseMessage published = await SendAsync(
            _alice, "Bike repairs", "I can fix punctures.", "Cobh, Co. Cork", [],
            others: [("kind", "TimeOrSkills"), ("availabilityDescription", "  Saturday mornings  ")]);
        Assert.Equal(HttpStatusCode.NoContent, published.StatusCode);

        JsonElement nearby = Assert.Single(await SearchAsync(_bob, "&kind=TimeOrSkills&availableOnly=true"));
        Assert.Equal(_id, nearby.GetProperty("id").GetGuid());
        Assert.Equal("TimeOrSkills", nearby.GetProperty("kind").GetString());
        Assert.Equal("Saturday mornings", nearby.GetProperty("availabilityDescription").GetString());
        Assert.Equal(14, nearby.GetProperty("distanceKm").GetInt32());
        Assert.Equal(JsonValueKind.Null, nearby.GetProperty("photoId").ValueKind);
        Assert.Empty(await SearchAsync(_bob, "&kind=Item"));
        JsonElement far = await _bob.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Dublin&radiusKm=25");
        Assert.Empty(far.GetProperty("listings").EnumerateArray());

        string path = $"/api/v1/listings/{_id}";
        JsonElement offer = await _bob.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("I can fix punctures.", offer.GetProperty("description").GetString());
        Assert.Equal("Saturday mornings", offer.GetProperty("availabilityDescription").GetString());
        Assert.Empty(offer.GetProperty("photoIds").EnumerateArray());
        using HttpResponseMessage request = await _bob.PutAsJsonAsync($"/api/v1/requests/{Guid.NewGuid()}",
            new { listingId = _id, purpose = "A repair", timing = "Saturday" });
        Assert.Equal(HttpStatusCode.Conflict, request.StatusCode);

        using HttpResponseMessage refused = await _bob.PutAsJsonAsync($"{path}/availability", new { isAvailable = false });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Single(await SearchAsync(_bob, ""));

        using HttpResponseMessage withdrawn = await _alice.PutAsJsonAsync($"{path}/availability", new { isAvailable = false });
        Assert.Equal(HttpStatusCode.NoContent, withdrawn.StatusCode);
        Assert.Empty(await SearchAsync(_bob, ""));
        Assert.Empty(await SearchAsync(_bob, "&kind=TimeOrSkills"));
        using HttpClient visitor = ClientFor(null);
        JsonElement oldLink = await visitor.GetFromJsonAsync<JsonElement>(path);
        Assert.False(oldLink.GetProperty("isAvailable").GetBoolean());
        Assert.DoesNotContain("Saturday mornings", oldLink.GetRawText());
        JsonElement ownOffer = await _alice.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Saturday mornings", ownOffer.GetProperty("availabilityDescription").GetString());

        JsonElement profile = await _alice.GetFromJsonAsync<JsonElement>(
            $"/api/v1/listings?memberId={offer.GetProperty("memberId").GetGuid()}");
        JsonElement summary = Assert.Single(profile.GetProperty("listings").EnumerateArray());
        Assert.False(summary.GetProperty("isAvailable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("photoId").ValueKind);

        using HttpResponseMessage restored = await _alice.PutAsJsonAsync($"{path}/availability", new { isAvailable = true });
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        JsonElement visible = Assert.Single(await SearchAsync(visitor, ""));
        Assert.Equal("Saturday mornings", visible.GetProperty("availabilityDescription").GetString());
    }

    [Fact]
    public async Task Should_RequireAvailabilityWhenEditingAnOfferAndAllowRemovingItsLastPhoto()
    {
        using HttpResponseMessage published = await SendAsync(
            _alice, "Garden help", "Weeding", "Cork", [Photo(SKColors.Green)],
            others: [("kind", "TimeOrSkills"), ("availabilityDescription", "Weekends")]);
        Assert.Equal(HttpStatusCode.NoContent, published.StatusCode);
        Assert.Single(await PhotoIdsAsync());

        using HttpResponseMessage invalid = await SendAsync(_alice, "Garden help", "Weeding", "Cork", [], address: "/details");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        JsonElement problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("availabilityDescription", Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
        Assert.Single(await PhotoIdsAsync());

        using HttpResponseMessage saved = await SendAsync(_alice, "Garden help", "Weeding", "Cork", [], address: "/details",
            others: [("availabilityDescription", "Monday afternoons")]);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        JsonElement result = Assert.Single(await SearchAsync(_bob, ""));
        Assert.Equal("Monday afternoons", result.GetProperty("availabilityDescription").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("photoId").ValueKind);
    }

    [Fact]
    public async Task Should_ShowTheNewDetailsAtOnce_When_TheOwnerEdits()
    {
        await PublishAsync(_alice, photos: [Photo(SKColors.Red), Photo(SKColors.Blue)]);
        Guid[] before = await PhotoIdsAsync();

        using HttpResponseMessage response = await EditAsync(
            _alice, title: "Long ladder", place: "Dublin", keep: [before[1], Guid.NewGuid()], photos: [Photo(SKColors.Lime)]);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        JsonElement listing = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Assert.Equal("Long ladder", listing.GetProperty("title").GetString());
        Assert.Equal("Eight metres", listing.GetProperty("description").GetString());
        Assert.Equal("Dublin", listing.GetProperty("area").GetString());
        Guid[] after = await PhotoIdsAsync();
        Assert.Equal(2, after.Length);
        Assert.Equal(before[1], after[0]);
        Assert.Equal(2, await WithDatabaseAsync(db => db.Photos.CountAsync()));
        using SKBitmap added = SKBitmap.Decode(await _bob.GetByteArrayAsync($"/api/v1/listings/{_id}/photos/{after[1]}"));
        Assert.True(added.GetPixel(5, 5).Green > 200);
        Assert.Empty(await SearchAsync(_bob, "")); // it moved away from Cork
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheEditIsWrong()
    {
        await PublishAsync(_alice);
        Guid[] photos = await PhotoIdsAsync();

        using HttpResponseMessage noPhotos = await EditAsync(_alice, keep: []);
        using HttpResponseMessage tooMany = await EditAsync(
            _alice, keep: photos, photos: [.. Enumerable.Repeat(Photo(SKColors.Red), 5)]);
        using HttpResponseMessage noTitle = await EditAsync(_alice, title: "", keep: photos);
        using HttpResponseMessage missing = await EditAsync(_alice, keep: photos, id: Guid.NewGuid());

        Assert.All([noPhotos, tooMany, noTitle], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Assert.Equal("Ladder", listing.GetProperty("title").GetString());
        Assert.Equal(photos, await PhotoIdsAsync());
    }

    [Fact]
    public async Task Should_BringProduceBack_When_TheOwnerChangesTheDate()
    {
        (await PublishProduceAsync("2026-07-02")).Dispose();
        Guid[] photos = await PhotoIdsAsync();

        using HttpResponseMessage late = await EditAsync(_alice, keep: photos, quantity: "1 kg", useBy: "2026-07-01");
        using HttpResponseMessage response = await EditAsync(_alice, keep: photos, quantity: "1 kg", useBy: "2026-07-09");

        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        JsonElement found = Assert.Single(await SearchAsync(_bob, ""));
        Assert.Equal("1 kg", found.GetProperty("quantity").GetString());
        Assert.Equal("2026-07-09", found.GetProperty("useBy").GetString());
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
    [InlineData("kind", "place=Cork&radiusKm=25&kind=9")]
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
    public async Task Should_PaginateMemberListingsWithoutDuplicates_When_MemberHasSeveralPages()
    {
        Guid[] ids = [.. Enumerable.Range(0, 25).Select(_ => Guid.NewGuid())];
        for (int i = 0; i < ids.Length; i++)
            await PublishAsync(_alice, title: $"Item {i}", photos: [Photo(SKColors.Red), Photo(SKColors.Blue)], id: ids[i]);

        // Give two listings the same timestamp to verify deterministic tie-breaking by Id ascending.
        Guid firstTied = ids[23];
        Guid secondTied = ids[24];
        DateTimeOffset sharedTimestamp = await WithDatabaseAsync(db =>
            db.Listings.Where(listing => listing.Id == secondTied).Select(listing => listing.PublishedAtUtc).SingleAsync());
        await WithDatabaseAsync(db =>
            db.Listings.Where(listing => listing.Id == firstTied)
                .ExecuteUpdateAsync(update => update.SetProperty(listing => listing.PublishedAtUtc, sharedTimestamp)));

        JsonElement firstListing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ids[0]}");
        Guid memberId = firstListing.GetProperty("memberId").GetGuid();
        Guid expectedCoverPhotoId = firstListing.GetProperty("photoIds")[0].GetGuid();

        JsonElement page1 = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings?memberId={memberId}");
        JsonElement page2 = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings?memberId={memberId}&page=2");
        JsonElement page3 = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings?memberId={memberId}&page=3");

        Assert.True(page1.GetProperty("hasMore").GetBoolean());
        Assert.False(page2.GetProperty("hasMore").GetBoolean());
        Assert.False(page3.GetProperty("hasMore").GetBoolean());
        Assert.Equal(20, page1.GetProperty("listings").GetArrayLength());
        Assert.Equal(5, page2.GetProperty("listings").GetArrayLength());
        Assert.Equal(0, page3.GetProperty("listings").GetArrayLength());

        JsonElement[] allItems =
        [
            .. page1.GetProperty("listings").EnumerateArray(),
            .. page2.GetProperty("listings").EnumerateArray()
        ];
        Guid[] returnedIds = [.. allItems.Select(item => item.GetProperty("id").GetGuid())];
        Assert.Equal(25, returnedIds.Distinct().Count());

        Guid[] expectedOrder =
        [
            .. new[] { firstTied, secondTied }.OrderBy(id => new System.Data.SqlTypes.SqlGuid(id)),
            .. ids.Take(23).Reverse()
        ];
        Assert.Equal(expectedOrder, returnedIds);

        // Verify exact 8 summary fields and cover photo selection (lowest Position).
        JsonElement oldest = allItems.Last();
        Assert.Equal(
            ["area", "hasExpired", "id", "isAvailable", "isOnLoan", "kind", "photoId", "title"],
            oldest.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(expectedCoverPhotoId, oldest.GetProperty("photoId").GetGuid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public async Task Should_RejectInvalidPage_When_ListingMemberListings(int page)
    {
        using HttpResponseMessage response = await _bob.GetAsync($"/api/v1/listings?memberId={Guid.NewGuid()}&page={page}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["page"], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Fact]
    public async Task Should_ProjectOnlySummaryColumnsAndBoundQuery_When_ListingMemberListings()
    {
        await PublishAsync(_alice, photos: [Photo(SKColors.Red), Photo(SKColors.Blue)]);
        JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Guid memberId = listing.GetProperty("memberId").GetGuid();

        SqlLog.Clear();
        JsonElement page = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/listings?memberId={memberId}&page=1");
        Assert.Single(page.GetProperty("listings").EnumerateArray());

        string sql = Assert.Single(SqlLog.Commands, command => command.Contains("[sharing].[Listings]", StringComparison.Ordinal));
        Assert.DoesNotContain("[Description]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Quantity]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LEFT JOIN [sharing].[Photos]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TOP(1)", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY [l].[PublishedAtUtc] DESC, [l].[Id]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FETCH NEXT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ROWS ONLY", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_ListThePlacesWithoutSignIn()
    {
        using HttpClient visitor = ClientFor(null);
        Assert.Contains("Mullingar, Co. Westmeath", (await visitor.GetFromJsonAsync<string[]>("/api/v1/places"))!);
    }

    [Fact]
    public async Task Should_MatchHaversineAtRadiusBoundariesAndSeekIndexes_When_HistoricalListingsAccumulate()
    {
        // Publish one listing through the API so Alice's member ID is known.
        Assert.Equal(HttpStatusCode.NoContent, await PublishAsync(_alice, title: "Cork Seed", place: "Cork"));
        JsonElement seed = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}");
        Guid aliceId = seed.GetProperty("memberId").GetGuid();

        PlaceDirectory places = _factory.Services.GetRequiredService<PlaceDirectory>();
        Area cork = places.Find("Cork")!;
        Area dublin = places.Find("Dublin")!;
        Area galway = places.Find("Galway")!;
        Area carndonagh = places.Find("Carndonagh, Co. Donegal")!;

        const int radiusKm = 25;
        const double earthRadiusKm = 6371;
        const double radian = Math.PI / 180;
        double latPerKm = 1.0 / (earthRadiusKm * radian);
        double lonPerKm = latPerKm / Math.Cos(cork.Latitude * radian);

        // Place boundary listings in all four cardinal directions: just inside (24.9 km) and just outside (25.1 km).
        (string Title, double Lat, double Lon, bool ExpectedInside)[] boundaryCases =
        [
            ("North Inside", cork.Latitude + (24.9 * latPerKm), cork.Longitude, true),
            ("North Outside", cork.Latitude + (25.1 * latPerKm), cork.Longitude, false),
            ("South Inside", cork.Latitude - (24.9 * latPerKm), cork.Longitude, true),
            ("South Outside", cork.Latitude - (25.1 * latPerKm), cork.Longitude, false),
            ("East Inside", cork.Latitude, cork.Longitude + (24.9 * lonPerKm), true),
            ("East Outside", cork.Latitude, cork.Longitude + (25.1 * lonPerKm), false),
            ("West Inside", cork.Latitude, cork.Longitude - (24.9 * lonPerKm), true),
            ("West Outside", cork.Latitude, cork.Longitude - (25.1 * lonPerKm), false)
        ];

        string connectionString = await WithDatabaseAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        Dictionary<string, Guid> expectedFirstPhotoByTitle = [];
        DateTimeOffset baseTime = Clock.GetUtcNow().AddMinutes(-30);
        byte[] dummyPhotoBytes = new byte[8192];
        Random.Shared.NextBytes(dummyPhotoBytes);

        // Bulk-seed 4,000 historical unavailable + out-of-radius listings with 3 photos each, plus boundary listings.
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync();
            using DataTable listingsTable = CreateListingsTable();
            using DataTable photosTable = CreatePhotosTable();

            void AddListing(
                Guid listingId, string title, string areaName, double lat, double lon, bool isAvailable, DateTimeOffset publishedAt)
            {
                listingsTable.Rows.Add(
                    listingId, aliceId, (int)ListingKind.Item, title, "Seeded description for performance regression test.",
                    DBNull.Value, DBNull.Value, areaName, lat, lon, isAvailable, DBNull.Value, false, false, publishedAt);

                // Insert photos in non-sorted position order (2, 0, 1) to verify Position ordering via index.
                Guid firstPhotoId = Guid.NewGuid();
                expectedFirstPhotoByTitle[title] = firstPhotoId;
                photosTable.Rows.Add(Guid.NewGuid(), listingId, 2, dummyPhotoBytes);
                photosTable.Rows.Add(firstPhotoId, listingId, 0, dummyPhotoBytes);
                photosTable.Rows.Add(Guid.NewGuid(), listingId, 1, dummyPhotoBytes);
            }

            foreach ((string title, double lat, double lon, _) in boundaryCases)
                AddListing(Guid.NewGuid(), title, "Boundary", lat, lon, isAvailable: true, baseTime.AddSeconds(1));

            AddListing(Guid.NewGuid(), "Carndonagh Far", carndonagh.Name, carndonagh.Latitude, carndonagh.Longitude, isAvailable: true, baseTime);

            Area[] farAreas = [dublin, galway, carndonagh];
            for (int i = 0; i < 4000; i++)
            {
                // Half historical unavailable in Cork (filtered out by [IsAvailable] = 1), half available far away.
                bool historicalUnavailable = i % 2 == 0;
                Area area = historicalUnavailable ? cork : farAreas[i % farAreas.Length];
                AddListing(
                    Guid.NewGuid(),
                    $"Seeded {i}",
                    area.Name,
                    area.Latitude,
                    area.Longitude,
                    isAvailable: !historicalUnavailable,
                    baseTime.AddSeconds(-i));
            }

            using (var bulkListings = new SqlBulkCopy(connection))
            {
                bulkListings.DestinationTableName = "[sharing].[Listings]";
                foreach (DataColumn column in listingsTable.Columns)
                    bulkListings.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                await bulkListings.WriteToServerAsync(listingsTable);
            }

            using (var bulkPhotos = new SqlBulkCopy(connection))
            {
                bulkPhotos.DestinationTableName = "[sharing].[Photos]";
                foreach (DataColumn column in photosTable.Columns)
                    bulkPhotos.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                await bulkPhotos.WriteToServerAsync(photosTable);
            }

            await using var statsCommand = new SqlCommand(
                "UPDATE STATISTICS [sharing].[Listings] WITH FULLSCAN; UPDATE STATISTICS [sharing].[Photos] WITH FULLSCAN;",
                connection);
            await statsCommand.ExecuteNonQueryAsync();
        }

        // 1. Verify exact boundary-radius parity and first-photo selection via the HTTP API.
        using HttpClient visitor = ClientFor(null);
        JsonElement near25 = await visitor.GetFromJsonAsync<JsonElement>($"/api/v1/listings/nearby?place=Cork&radiusKm={radiusKm}");
        JsonElement[] nearListings = [.. near25.GetProperty("listings").EnumerateArray()];
        string[] foundTitles = [.. nearListings.Select(x => x.GetProperty("title").GetString()!)];

        Assert.Contains("Cork Seed", foundTitles);
        foreach ((string title, _, _, bool expectedInside) in boundaryCases)
        {
            if (expectedInside)
            {
                Assert.Contains(title, foundTitles);
                JsonElement item = nearListings.Single(x => x.GetProperty("title").GetString() == title);
                Assert.Equal(25, item.GetProperty("distanceKm").GetInt32());
                Assert.Equal(expectedFirstPhotoByTitle[title], item.GetProperty("photoId").GetGuid());
            }
            else
                Assert.DoesNotContain(title, foundTitles);
        }

        // 2. Verify max 500 km radius still includes Malin, Co. Donegal at the far north of the island.
        JsonElement near500 = await visitor.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=500");
        Assert.True(near500.GetProperty("hasMore").GetBoolean());

        // 3. Capture the exact SQL generated by Listings.FindNearbyAsync and verify the SQL Server execution plan & logical reads.
        var capture = new QueryCaptureInterceptor();
        var options = new DbContextOptionsBuilder<SharingDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(capture)
            .Options;
        await using (var capturingDb = new SharingDbContext(options))
        {
            var listings = new Listings(capturingDb, null!, Clock);
            (IReadOnlyList<NearbyListing> results, _) = await listings.FindNearbyAsync(
                new NearbySearchQuery(cork, radiusKm, Kind: null, AvailableOnly: false, HiddenOwners: [], Page: 1),
                CancellationToken.None);
            Assert.Equal(5, results.Count);
        }

        Assert.NotNull(capture.CommandText);
        (XDocument planXml, Dictionary<string, int> logicalReads) = await CapturePlanAndIoAsync(
            connectionString, capture.CommandText!, capture.Parameters);

        XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
        XElement[] relOps = [.. planXml.Descendants(ns + "RelOp")];

        Assert.Contains(relOps, op =>
            op.Attribute("PhysicalOp")?.Value == "Index Seek" &&
            op.Descendants(ns + "Object").Any(obj => obj.Attribute("Index")?.Value == "[IX_Listings_NearbyAvailable]"));
        Assert.DoesNotContain(relOps, op =>
            op.Attribute("PhysicalOp")?.Value is "Clustered Index Scan" or "Table Scan" &&
            op.Descendants(ns + "Object").Any(obj => obj.Attribute("Table")?.Value == "[Listings]"));

        Assert.Contains(relOps, op =>
            op.Attribute("PhysicalOp")?.Value == "Index Seek" &&
            op.Descendants(ns + "Object").Any(obj => obj.Attribute("Index")?.Value == "[IX_Photos_ListingId_Position]"));
        Assert.DoesNotContain(relOps, op =>
            op.Attribute("PhysicalOp")?.Value is "Key Lookup" or "Clustered Index Seek" or "Clustered Index Scan" &&
            op.Descendants(ns + "Object").Any(obj => obj.Attribute("Table")?.Value == "[Photos]"));

        Assert.InRange(logicalReads.GetValueOrDefault("Listings"), 1, 50);
        Assert.InRange(logicalReads.GetValueOrDefault("Photos"), 1, 50);
    }

    private static DataTable CreateListingsTable()
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("MemberId", typeof(Guid));
        table.Columns.Add("Kind", typeof(int));
        table.Columns.Add("Title", typeof(string));
        table.Columns.Add("Description", typeof(string));
        table.Columns.Add("Quantity", typeof(string));
        table.Columns.Add("UseBy", typeof(DateTime));
        table.Columns.Add("Area_Name", typeof(string));
        table.Columns.Add("Area_Latitude", typeof(double));
        table.Columns.Add("Area_Longitude", typeof(double));
        table.Columns.Add("IsAvailable", typeof(bool));
        table.Columns.Add("PromisedTo", typeof(Guid));
        table.Columns.Add("IsOnLoan", typeof(bool));
        table.Columns.Add("IsHidden", typeof(bool));
        table.Columns.Add("PublishedAtUtc", typeof(DateTimeOffset));
        return table;
    }

    private static DataTable CreatePhotosTable()
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("ListingId", typeof(Guid));
        table.Columns.Add("Position", typeof(int));
        table.Columns.Add("Content", typeof(byte[]));
        return table;
    }

    private static async Task<(XDocument PlanXml, Dictionary<string, int> LogicalReads)> CapturePlanAndIoAsync(
        string connectionString, string sql, IReadOnlyList<(string Name, object? Value, SqlDbType DbType)> parameters)
    {
        Dictionary<string, int> logicalReads = new(StringComparer.OrdinalIgnoreCase);
        XDocument? planXml = null;

        await using var connection = new SqlConnection(connectionString);
        connection.InfoMessage += (_, args) =>
        {
            foreach (Match match in Regex.Matches(args.Message, @"Table '([^']+)'\. Scan count \d+, logical reads (\d+)"))
                logicalReads[match.Groups[1].Value] = logicalReads.GetValueOrDefault(match.Groups[1].Value) + int.Parse(match.Groups[2].Value);
        };
        await connection.OpenAsync();

        await using (var setup = new SqlCommand("SET STATISTICS IO ON; SET STATISTICS XML ON;", connection))
            await setup.ExecuteNonQueryAsync();

        await using (var command = new SqlCommand(sql, connection))
        {
            foreach ((string name, object? value, SqlDbType dbType) in parameters)
                command.Parameters.Add(new SqlParameter(name, dbType) { Value = value ?? DBNull.Value });

            await using SqlDataReader reader = await command.ExecuteReaderAsync();
            do
            {
                while (await reader.ReadAsync())
                    if (reader.FieldCount == 1 && reader.GetValue(0) is string xml && xml.Contains("<ShowPlanXML", StringComparison.Ordinal))
                        planXml = XDocument.Parse(xml);
            }
            while (await reader.NextResultAsync());
        }

        Assert.NotNull(planXml);
        return (planXml, logicalReads);
    }

    private sealed class QueryCaptureInterceptor : DbCommandInterceptor
    {
        public string? CommandText { get; private set; }
        public List<(string Name, object? Value, SqlDbType DbType)> Parameters { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[sharing].[Listings]", StringComparison.Ordinal))
            {
                CommandText = command.CommandText;
                Parameters.Clear();
                foreach (SqlParameter parameter in command.Parameters)
                    Parameters.Add((parameter.ParameterName, parameter.Value, parameter.SqlDbType));
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private async Task<HttpStatusCode> PublishAsync(
        HttpClient client, string title = "Ladder", byte[][]? photos = null, string place = "cork", Guid? id = null)
    {
        using HttpResponseMessage response =
            await SendAsync(client, title, "Six metres", place, photos ?? [Photo(SKColors.Red)], id);
        return response.StatusCode;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string? title, string? description, string? place, byte[][] photos, Guid? id = null, string address = "",
        params (string Name, string? Value)[] others)
    {
        using var form = new MultipartFormDataContent();
        foreach ((string name, string? value) in others.Concat([("title", title), ("description", description), ("place", place)]))
            if (value is not null)
                form.Add(new StringContent(value), name);
        foreach (byte[] photo in photos)
            form.Add(new ByteArrayContent(photo), "photos", "photo.jpg");
        return await client.PutAsync($"/api/v1/listings/{id ?? _id}{address}", form);
    }

    private Task<HttpResponseMessage> PublishProduceAsync(string useBy) => SendAsync(
        _alice, "Apples", "Bramleys", "Cork", [Photo(SKColors.Red)],
        others: [("kind", "Produce"), ("quantity", "3 kg"), ("useBy", useBy)]);

    private Task<HttpResponseMessage> EditAsync(
        HttpClient client, Guid[] keep, string title = "Ladder", string place = "Cork", byte[][]? photos = null, Guid? id = null,
        string? quantity = null, string? useBy = null) => SendAsync(
        client, title, "Eight metres", place, photos ?? [], id, "/details",
        [("quantity", quantity), ("useBy", useBy), .. keep.Select(photo => ("keepPhotos", (string?)photo.ToString()))]);

    private async Task<Guid[]> PhotoIdsAsync() =>
        [.. (await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_id}")).GetProperty("photoIds").EnumerateArray()
            .Select(photo => photo.GetGuid())];

    private static async Task<JsonElement[]> SearchAsync(HttpClient client, string filter) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=25" + filter))
            .GetProperty("listings").EnumerateArray()];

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

    private sealed class SqlCaptureLoggerProvider : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _commands = new();

        public IReadOnlyList<string> Commands => [.. _commands];

        public void Clear() => _commands.Clear();

        public ILogger CreateLogger(string categoryName) =>
            categoryName == DbLoggerCategory.Database.Command.Name
                ? new CommandLogger(_commands)
                : NullLogger.Instance;

        public void Dispose() { }

        private sealed class CommandLogger(System.Collections.Concurrent.ConcurrentQueue<string> commands) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (eventId.Id == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted.Id)
                    commands.Enqueue(formatter(state, exception));
            }
        }

        private sealed class NullLogger : ILogger
        {
            public static readonly NullLogger Instance = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => false;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
        }
    }
}
