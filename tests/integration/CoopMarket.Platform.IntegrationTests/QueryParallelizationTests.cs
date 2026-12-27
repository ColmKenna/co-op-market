using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit.Abstractions;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class QueryParallelizationTests : IAsyncLifetime
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMilliseconds(1)
    };

    private readonly ITestOutputHelper _output;
    private readonly QueryProbeInterceptor _probe = new();
    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;
    private readonly Guid _listingId = Guid.NewGuid();
    private readonly Guid _requestId = Guid.NewGuid();
    private HttpClient _alice = null!;
    private HttpClient _bob = null!;
    private HttpClient _charlie = null!;
    private Guid _aliceId;

    public QueryParallelizationTests(SqlServerFixture sqlServer, ITestOutputHelper output)
    {
        _output = output;
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.ConfigureDbContext<MembersDbContext>(options => options.AddInterceptors(_probe));
                services.ConfigureDbContext<SharingDbContext>(options => options.AddInterceptors(_probe));
                services.ConfigureDbContext<ExchangesDbContext>(options => options.AddInterceptors(_probe));
            });
        });
    }

    public async Task InitializeAsync()
    {
        _alice = await SignInAsync("alice", "Ally");
        _bob = await SignInAsync("bob", "Bobby");
        _charlie = await SignInAsync("charlie", "Charlie");

        Assert.Equal(HttpStatusCode.NoContent, await PublishListingAsync(_alice, _listingId, "Cork"));
        JsonElement listing = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{_listingId}");
        _aliceId = listing.GetProperty("memberId").GetGuid();

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _bob.PutAsJsonAsync($"/api/v1/requests/{_requestId}", new
            {
                listingId = _listingId,
                purpose = "Painting the hallway",
                timing = "This weekend"
            })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _alice.PutAsJsonAsync($"/api/v1/requests/{_requestId}/answer", new { accept = true })).StatusCode);

        Guid proposalId = Guid.NewGuid();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _bob.PutAsJsonAsync($"/api/v1/exchanges/{_requestId}/proposals/{proposalId}", new
            {
                inReturn = "Fresh eggs",
                returnBy = "2026-07-10"
            })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _alice.PostAsync($"/api/v1/exchanges/{_requestId}/proposals/{proposalId}/acceptance", content: null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _alice.PutAsJsonAsync($"/api/v1/exchanges/{_requestId}/handover", new { termsId = proposalId })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _bob.PutAsJsonAsync($"/api/v1/exchanges/{_requestId}/handover", new { termsId = proposalId })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _alice.PostAsync($"/api/v1/exchanges/{_requestId}/return", content: null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _bob.PutAsJsonAsync($"/api/v1/exchanges/{_requestId}/review", new
            {
                rating = 5,
                comment = "Great ladder"
            })).StatusCode);
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new SharingDbContext(
            new DbContextOptionsBuilder<SharingDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_ProjectOnlyIdAndDisplayNameWithoutTracking_When_FindNamesAsyncRuns()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        MembersDbContext db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
        IMemberDirectory directory = scope.ServiceProvider.GetRequiredService<IMemberDirectory>();

        _probe.Reset();
        Dictionary<Guid, string> names = await directory.FindNamesAsync([_aliceId], CancellationToken.None);

        Assert.Equal("Ally", Assert.Single(names).Value);
        Assert.Empty(db.ChangeTracker.Entries<Member>());
        string sql = Assert.Single(_probe.Commands);
        Assert.Contains("[DisplayName]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[AccountId]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[JoinedAtUtc]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Area]", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)] // whom they blocked, or were blocked by, decides what they may find
    public async Task Should_LookUpNothingAboutOwners_When_GetNearbyMatchesNoListings(bool isSignedIn, int queries)
    {
        using HttpClient visitor = _factory.CreateClient();
        _probe.Reset();
        using HttpResponseMessage response = await (isSignedIn ? _bob : visitor).GetAsync("/api/v1/listings/nearby?place=Galway&radiusKm=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(body.GetProperty("listings").EnumerateArray());
        Assert.Equal(queries, _probe.Commands.Count);
    }

    [Fact]
    public async Task Should_RunCrossContextQueriesConcurrently_When_SimulatedLatencyIsPresent()
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(120);

        // 1. GET /api/v1/listings/nearby (with matches): Sharing -> (Members || Exchanges)
        await AssertConcurrentAsync(
            "GET /api/v1/listings/nearby",
            async () => Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync("/api/v1/listings/nearby?place=Cork&radiusKm=10")).StatusCode),
            delay);

        // 2. GET /api/v1/listings/{id} as owner: (Sharing || Members) -> (Members verifications || Exchanges reviews)
        await AssertConcurrentAsync(
            "GET /api/v1/listings/{id} (owner)",
            async () => Assert.Equal(HttpStatusCode.OK, (await _alice.GetAsync($"/api/v1/listings/{_listingId}")).StatusCode),
            delay);

        // 3. GET /api/v1/listings/{id} as another member
        await AssertConcurrentAsync(
            "GET /api/v1/listings/{id} (other)",
            async () => Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/listings/{_listingId}")).StatusCode),
            delay);

        // 4. GET /api/v1/requests/{id}: (Exchanges || Members) -> (Members || Exchanges)
        await AssertConcurrentAsync(
            "GET /api/v1/requests/{id}",
            async () => Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/requests/{_requestId}")).StatusCode),
            delay);

        // 5. GET /api/v1/exchanges/{id}: AsPartyAsync runs (Exchanges || Members), then sequential Exchanges queries
        await AssertConcurrentAsync(
            "GET /api/v1/exchanges/{id}",
            async () => Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/exchanges/{_requestId}")).StatusCode),
            delay);

        // 6. GET /api/v1/members/{id}/reviews: (Members || Exchanges) -> (Members || Exchanges)
        await AssertConcurrentAsync(
            "GET /api/v1/members/{id}/reviews",
            async () => Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/members/{_aliceId}/reviews")).StatusCode),
            delay);

        // 7. GET /api/v1/listings?memberId={id}: Members (viewer) -> (Sharing || Members block pair check)
        await AssertConcurrentAsync(
            "GET /api/v1/listings?memberId={id}",
            async () => Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/listings?memberId={_aliceId}")).StatusCode),
            delay);
    }

    [Fact]
    public async Task Should_UseUnionAllEquijoinsWithoutOrPredicate_When_FindingBlocks()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        MembersDbContext db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
        IBlocks blocks = scope.ServiceProvider.GetRequiredService<IBlocks>();
        Guid bobId = await db.Members.Where(member => member.AccountId == "bob").Select(member => member.Id).SingleAsync();
        Guid charlieId = await db.Members.Where(member => member.AccountId == "charlie").Select(member => member.Id).SingleAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsync($"/api/v1/members/{bobId}/block", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _charlie.PutAsync($"/api/v1/members/{_aliceId}/block", null)).StatusCode);

        _probe.Reset();
        HashSet<Guid> byAccount = await blocks.FindForAccountAsync("alice", CancellationToken.None);
        Assert.Equal([bobId, charlieId], byAccount);
        string accountSql = Assert.Single(_probe.Commands);
        Assert.Contains("UNION ALL", accountSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("INNER JOIN [members].[Blocks]", accountSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" OR ", accountSql, StringComparison.OrdinalIgnoreCase);

        _probe.Reset();
        HashSet<Guid> byMember = await blocks.FindForAsync(_aliceId, CancellationToken.None);
        Assert.Equal([bobId, charlieId], byMember);
        string memberSql = Assert.Single(_probe.Commands);
        Assert.Contains("UNION ALL", memberSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" OR ", memberSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_UseIndexedExistsCheck_When_CheckingSingleBlockPair()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        MembersDbContext db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
        IBlocks blocks = scope.ServiceProvider.GetRequiredService<IBlocks>();
        Guid bobId = await db.Members.Where(member => member.AccountId == "bob").Select(member => member.Id).SingleAsync();

        _probe.Reset();
        Assert.False(await blocks.AreBlockedAsync(_aliceId, _aliceId, CancellationToken.None));
        Assert.Empty(_probe.Commands);

        _probe.Reset();
        Assert.False(await blocks.AreBlockedAsync(_aliceId, bobId, CancellationToken.None));
        string unblockedSql = Assert.Single(_probe.Commands);
        Assert.Contains("EXISTS", unblockedSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[members].[Blocks]", unblockedSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNION ALL", unblockedSql, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsync($"/api/v1/members/{bobId}/block", null)).StatusCode);

        _probe.Reset();
        Assert.True(await blocks.AreBlockedAsync(_aliceId, bobId, CancellationToken.None));
        Assert.Contains("EXISTS", Assert.Single(_probe.Commands), StringComparison.OrdinalIgnoreCase);

        _probe.Reset();
        Assert.True(await blocks.AreBlockedAsync(bobId, _aliceId, CancellationToken.None));
        Assert.Contains("EXISTS", Assert.Single(_probe.Commands), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_UsePairChecksAndSkipSelfOrVisitor_When_CallingBlockAwareEndpoints()
    {
        static bool IsDirectBlockQuery(string sql) =>
            sql.Contains("[members].[Blocks]", StringComparison.OrdinalIgnoreCase) &&
            !sql.Contains("[members].[Vouches]", StringComparison.OrdinalIgnoreCase);

        using HttpClient visitor = _factory.CreateClient();

        // GET /api/v1/listings/{id} skips block query for anonymous visitor and owner, uses EXISTS for other member.
        _probe.Reset();
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/api/v1/listings/{_listingId}")).StatusCode);
        Assert.DoesNotContain(_probe.Commands, IsDirectBlockQuery);

        _probe.Reset();
        Assert.Equal(HttpStatusCode.OK, (await _alice.GetAsync($"/api/v1/listings/{_listingId}")).StatusCode);
        Assert.DoesNotContain(_probe.Commands, IsDirectBlockQuery);

        _probe.Reset();
        Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/listings/{_listingId}")).StatusCode);
        string getBlockSql = Assert.Single(_probe.Commands, IsDirectBlockQuery);
        Assert.Contains("EXISTS", getBlockSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNION ALL", getBlockSql, StringComparison.OrdinalIgnoreCase);

        // GET /api/v1/listings?memberId=... skips block query for owner, uses single EXISTS check for other member.
        _probe.Reset();
        Assert.Equal(HttpStatusCode.OK, (await _alice.GetAsync($"/api/v1/listings?memberId={_aliceId}")).StatusCode);
        Assert.DoesNotContain(_probe.Commands, IsDirectBlockQuery);
        Assert.Equal(2, _probe.Commands.Count);

        _probe.Reset();
        Assert.Equal(HttpStatusCode.OK, (await _bob.GetAsync($"/api/v1/listings?memberId={_aliceId}")).StatusCode);
        string byMemberBlockSql = Assert.Single(_probe.Commands, IsDirectBlockQuery);
        Assert.Contains("EXISTS", byMemberBlockSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[members].[Members]", byMemberBlockSql, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, _probe.Commands.Count);

        // PUT /api/v1/requests/{id} (SendAsync) uses EXISTS pair check instead of loading full block set.
        _probe.Reset();
        using HttpResponseMessage sendResponse = await _charlie.PutAsJsonAsync($"/api/v1/requests/{Guid.NewGuid()}", new
        {
            listingId = _listingId,
            purpose = "Painting the hallway",
            timing = "This weekend"
        });
        Assert.Equal(HttpStatusCode.NoContent, sendResponse.StatusCode);
        string sendBlockSql = Assert.Single(_probe.Commands, IsDirectBlockQuery);
        Assert.Contains("EXISTS", sendBlockSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNION ALL", sendBlockSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_ReturnNotFoundBeforeForbid_When_ResourceIsMissingAndCallerIsUnauthorized()
    {
        Guid missingId = Guid.NewGuid();
        HttpClient strangerWithoutProfile = _factory.CreateClient();
        strangerWithoutProfile.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "stranger-no-profile|api||Stranger");

        using var editForm = new MultipartFormDataContent { { new StringContent("Ladder"), "title" } };
        using HttpResponseMessage editMissing = await strangerWithoutProfile.PutAsync(
            $"/api/v1/listings/{missingId}/details",
            editForm);
        Assert.Equal(HttpStatusCode.NotFound, editMissing.StatusCode);

        using HttpResponseMessage availabilityMissing = await strangerWithoutProfile.PutAsJsonAsync(
            $"/api/v1/listings/{missingId}/availability",
            new { isAvailable = false });
        Assert.Equal(HttpStatusCode.NotFound, availabilityMissing.StatusCode);

        using HttpResponseMessage deleteMissing = await strangerWithoutProfile.DeleteAsync($"/api/v1/listings/{missingId}");
        Assert.Equal(HttpStatusCode.NotFound, deleteMissing.StatusCode);

        using HttpResponseMessage requestMissing = await strangerWithoutProfile.GetAsync($"/api/v1/requests/{missingId}");
        Assert.Equal(HttpStatusCode.NotFound, requestMissing.StatusCode);

        using HttpResponseMessage answerMissing = await strangerWithoutProfile.PutAsJsonAsync(
            $"/api/v1/requests/{missingId}/answer",
            new { accept = true });
        Assert.Equal(HttpStatusCode.NotFound, answerMissing.StatusCode);

        using HttpResponseMessage exchangeMissing = await strangerWithoutProfile.GetAsync($"/api/v1/exchanges/{missingId}");
        Assert.Equal(HttpStatusCode.NotFound, exchangeMissing.StatusCode);

        using HttpResponseMessage reviewMissing = await strangerWithoutProfile.PutAsJsonAsync(
            $"/api/v1/exchanges/{missingId}/review",
            new { rating = 5, comment = "Missing" });
        Assert.Equal(HttpStatusCode.NotFound, reviewMissing.StatusCode);

        // Existing resources still return 403 Forbid for non-owners / non-parties.
        using HttpResponseMessage availabilityForbid = await _charlie.PutAsJsonAsync(
            $"/api/v1/listings/{_listingId}/availability",
            new { isAvailable = false });
        Assert.Equal(HttpStatusCode.Forbidden, availabilityForbid.StatusCode);

        using HttpResponseMessage requestForbid = await _charlie.GetAsync($"/api/v1/requests/{_requestId}");
        Assert.Equal(HttpStatusCode.Forbidden, requestForbid.StatusCode);

        using HttpResponseMessage exchangeForbid = await _charlie.GetAsync($"/api/v1/exchanges/{_requestId}");
        Assert.Equal(HttpStatusCode.Forbidden, exchangeForbid.StatusCode);
    }

    private async Task AssertConcurrentAsync(string label, Func<Task> action, TimeSpan perQueryDelay)
    {
        // Warm up EF Core query compilation and SQL Server plan cache before timing.
        await action();

        using IDisposable latency = _probe.WithDelay(perQueryDelay);
        _probe.Reset();
        var watch = Stopwatch.StartNew();
        await action();
        watch.Stop();

        int queryCount = _probe.Commands.Count;
        double sequentialFloorMs = queryCount * perQueryDelay.TotalMilliseconds;
        _output.WriteLine(
            $"{label}: {queryCount} SQL queries, maxInFlight={_probe.MaxInFlight}, elapsed={watch.Elapsed.TotalMilliseconds:F1}ms (sequential floor={sequentialFloorMs:F1}ms)");
        Assert.True(queryCount >= 2, $"Expected at least 2 SQL queries, saw {queryCount}.");
        Assert.True(_probe.MaxInFlight >= 2, $"Expected overlapping cross-context queries, max in-flight was {_probe.MaxInFlight}.");
        Assert.True(
            watch.Elapsed.TotalMilliseconds < sequentialFloorMs,
            $"Expected parallel elapsed ({watch.Elapsed.TotalMilliseconds:F1} ms) < sequential floor ({sequentialFloorMs:F1} ms for {queryCount} queries).");
    }

    private async Task<HttpClient> SignInAsync(string accountId, string displayName)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{accountId}|api||{displayName}");
        using HttpResponseMessage profile = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        profile.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<HttpStatusCode> PublishListingAsync(HttpClient client, Guid id, string place)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Ladder"), "title" },
            { new StringContent("Six metres"), "description" },
            { new StringContent(place), "place" },
            { new ByteArrayContent(CreatePhoto()), "photos", "ladder.png" }
        };
        using HttpResponseMessage response = await client.PutAsync($"/api/v1/listings/{id}", form);
        return response.StatusCode;
    }

    private static byte[] CreatePhoto()
    {
        using var bitmap = new SKBitmap(20, 20);
        bitmap.Erase(SKColors.Red);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private sealed class QueryProbeInterceptor : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _commands = new();
        private TimeSpan _delay;
        private int _inFlight;
        private int _maxInFlight;

        public IReadOnlyCollection<string> Commands => [.. _commands];
        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public void Reset()
        {
            while (_commands.TryDequeue(out _)) { }
            Interlocked.Exchange(ref _inFlight, 0);
            Interlocked.Exchange(ref _maxInFlight, 0);
        }

        public IDisposable WithDelay(TimeSpan delay)
        {
            _delay = delay;
            return new ResetDelay(this);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            int current = Interlocked.Increment(ref _inFlight);
            UpdateMax(current);
            if (_delay > TimeSpan.Zero)
                await Task.Delay(_delay, cancellationToken);
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Decrement(ref _inFlight);
            return new ValueTask<DbDataReader>(result);
        }

        public override Task CommandFailedAsync(
            DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            Interlocked.Decrement(ref _inFlight);
            return Task.CompletedTask;
        }

        private void UpdateMax(int current)
        {
            while (true)
            {
                int observed = Volatile.Read(ref _maxInFlight);
                if (current <= observed || Interlocked.CompareExchange(ref _maxInFlight, current, observed) == observed)
                    return;
            }
        }

        private sealed class ResetDelay(QueryProbeInterceptor probe) : IDisposable
        {
            public void Dispose() => probe._delay = TimeSpan.Zero;
        }
    }
}
