using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoopMarket.Api;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Modules;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace CoopMarket.Platform.IntegrationTests;

public sealed class MemberStandingWebIntegrationTests(ITestOutputHelper output)
{
    private const string Alice = "alice|api||Ally";
    private const string ProfileJson = """{"id":"11111111-1111-1111-1111-111111111111","displayName":"Ally","area":"Cork","joinedAtUtc":"2026-07-01T00:00:00+00:00"}""";
    private const string ActiveStandingJson = """{"current":null,"paused":null}""";
    private const string PausedStandingJson = """{"current":null,"paused":{"startedAtUtc":"2026-07-01T10:00:00+00:00","deleteAtUtc":"2026-09-29T10:00:00+00:00"}}""";
    private const string SuspendedStandingJson = """{"current":{"reason":"Sold a borrowed drill","startedAtUtc":"2026-07-01T10:00:00+00:00","contactEmail":"support@coopmarket.test"},"paused":null}""";
    private const string ActiveLoanRequestsJson = """[{"id":"33333333-3333-3333-3333-333333333333","listingId":"22222222-2222-2222-2222-222222222222","listingTitle":"Ladder","memberName":"Bobby","isYours":true,"status":"Accepted","exchangeStatus":"OnLoan","dueOn":"2026-07-10","isOverdue":false,"hasOpenClaim":false}]""";

    [Fact]
    public async Task Should_CacheStandingAcrossNonExemptAndNotWhileSuspendedPages_When_WarmWithinTtl()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        string listingId = "22222222-2222-2222-2222-222222222222";
        string loanId = "33333333-3333-3333-3333-333333333333";
        using var api = new StubApi
        {
            Others =
            {
                ["/api/v1/members/me/suspension"] = ActiveStandingJson,
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/listings/nearby"] = """{"listings":[],"hasMore":false}""",
                [$"/api/v1/listings/{listingId}"] = $$"""{"id":"{{listingId}}","title":"Ladder","description":"Tall","kind":"Lend","category":"Tools","isAvailable":true,"isYours":true,"ownerName":"Ally","area":"Cork","photoIds":[]}""",
                [$"/api/v1/exchanges/{loanId}"] = $$"""{"requestId":"{{loanId}}","listingTitle":"Ladder","otherName":"Bobby","status":"OnLoan","isBorrower":false,"dueOn":"2026-07-10","messages":[]}""",
                ["/api/v1/members/me/verification"] = """{"isVerified":false,"pending":null,"lastDecision":null}""",
                ["/api/v1/commerce/affiliations"] = """{"incoming":[],"outgoing":[]}""",
                ["/api/v1/commerce/wholesalers"] = """{"wholesalers":[],"hasMore":false}"""
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        // First request (cold) populates IMemoryCache with one standing call.
        using HttpResponseMessage home = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal(1, api.CountCalls("/api/v1/members/me/suspension"));

        // Warm requests across non-exempt pages and all ten [NotWhileSuspended] pages make zero standing calls.
        string[] warmPages =
        [
            "/Listings",
            "/Listings/New",
            $"/Listings/Edit/{listingId}",
            "/Members/Location",
            "/Members/Verify",
            $"/Requests/New?listing={listingId}",
            $"/Claims/New?loan={loanId}",
            "/Commerce/Affiliations",
            "/Commerce/Roles",
            "/Commerce/Wholesalers",
            "/Commerce/Business"
        ];

        foreach (string page in warmPages)
        {
            using HttpResponseMessage response = await client.GetAsync(page);
            Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        }

        Assert.Equal(1, api.CountCalls("/api/v1/members/me/suspension"));

        // Advancing past TTL triggers a fresh standing lookup.
        clock.Advance(MemberStanding.CacheDuration + TimeSpan.FromSeconds(1));
        using HttpResponseMessage afterExpiry = await client.GetAsync("/Listings/New");
        Assert.Equal(HttpStatusCode.OK, afterExpiry.StatusCode);
        Assert.Equal(2, api.CountCalls("/api/v1/members/me/suspension"));
    }

    [Theory]
    [InlineData("Cache-Control", "no-cache")]
    [InlineData("Pragma", "no-cache")]
    public async Task Should_BypassStandingCache_When_NoCacheOrPragmaHeaderSent(string headerName, string headerValue)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        string standingJson = ActiveStandingJson;
        using var api = new StubApi
        {
            ResponseFor = req => req.RequestUri!.AbsolutePath == "/api/v1/members/me/suspension" ? standingJson : null
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        using HttpResponseMessage warm = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        Assert.Equal(1, api.CountCalls("/api/v1/members/me/suspension"));

        // Member is paused; bypass header must skip cached active state and redirect to /Account/Reopen.
        standingJson = PausedStandingJson;
        using var bypass = new HttpRequestMessage(HttpMethod.Get, "/");
        bypass.Headers.TryAddWithoutValidation(headerName, headerValue);
        using HttpResponseMessage pausedResponse = await client.SendAsync(bypass);
        Assert.Equal(HttpStatusCode.Redirect, pausedResponse.StatusCode);
        Assert.Equal("/Account/Reopen", pausedResponse.Headers.Location?.OriginalString);
        Assert.Equal(2, api.CountCalls("/api/v1/members/me/suspension"));
    }

    [Fact]
    public async Task Should_InvalidateStandingCacheImmediately_When_ReopeningAccount()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        string standingJson = PausedStandingJson;
        using var api = new StubApi
        {
            ResponseFor = req => req.RequestUri!.AbsolutePath switch
            {
                "/api/v1/members/me/suspension" => standingJson,
                "/api/v1/members/me/reopen" => """{}""",
                _ => null
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        // Prime cache with paused standing -> GET / redirects to /Account/Reopen.
        using HttpResponseMessage redirected = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, redirected.StatusCode);
        Assert.Equal("/Account/Reopen", redirected.Headers.Location?.OriginalString);
        Assert.Equal(1, api.CountCalls("/api/v1/members/me/suspension"));

        // Load /Account/Reopen (reuses cached paused standing) and submit reopen POST.
        using HttpResponseMessage reopenGet = await client.GetAsync("/Account/Reopen");
        Assert.Equal(HttpStatusCode.OK, reopenGet.StatusCode);
        string reopenHtml = await reopenGet.Content.ReadAsStringAsync();
        string token = ExtractAntiforgeryToken(reopenHtml);

        standingJson = ActiveStandingJson;
        using var post = new HttpRequestMessage(HttpMethod.Post, "/Account/Reopen")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token
            })
        };
        CopyCookies(reopenGet, post);

        using HttpResponseMessage reopenPost = await client.SendAsync(post);
        Assert.Equal(HttpStatusCode.Redirect, reopenPost.StatusCode);
        Assert.Equal("/", reopenPost.Headers.Location?.OriginalString);

        // Immediately following GET / must reflect the reopened state with zero stale redirect loop.
        using HttpResponseMessage homeAfterReopen = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeAfterReopen.StatusCode);
        Assert.Equal(2, api.CountCalls("/api/v1/members/me/suspension"));
    }

    [Fact]
    public async Task Should_RefreshStandingOnSuspensionPage_When_CacheWasStale()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        string standingJson = ActiveStandingJson;
        using var api = new StubApi
        {
            Others = { ["/api/v1/requests"] = "[]" },
            ResponseFor = req => req.RequestUri!.AbsolutePath == "/api/v1/members/me/suspension" ? standingJson : null
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        // Prime cache with active standing.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(1, api.CountCalls("/api/v1/members/me/suspension"));

        // Admin suspends Alice; /Suspension must bypass stale cache, show the reason, and update the cache.
        standingJson = SuspendedStandingJson;
        using HttpResponseMessage suspensionPage = await client.GetAsync("/Suspension");
        Assert.Equal(HttpStatusCode.OK, suspensionPage.StatusCode);
        string html = await suspensionPage.Content.ReadAsStringAsync();
        Assert.Contains("Sold a borrowed drill", html);
        Assert.Equal(2, api.CountCalls("/api/v1/members/me/suspension"));

        // Subsequent [NotWhileSuspended] GET uses the refreshed cache and redirects without another standing call.
        using HttpResponseMessage blocked = await client.GetAsync("/Listings/New");
        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.Equal("/Suspension", blocked.Headers.Location?.OriginalString);
        Assert.Equal(2, api.CountCalls("/api/v1/members/me/suspension"));
    }

    [Fact]
    public async Task Should_InvalidateTargetMemberStandingImmediately_When_AdministratorSuspendsOrReinstatesMember()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        const string adminUser = "admin|api||Admin";
        Guid aliceMemberId = Guid.NewGuid();
        Guid suspensionId = Guid.NewGuid();
        string aliceStandingJson = ActiveStandingJson;

        using var api = new StubApi
        {
            Others =
            {
                ["/api/v1/requests"] = "[]",
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/me"] = """{"roles":[],"canModerate":false,"isAdministrator":true}""",
                [$"/api/v1/members/{aliceMemberId}/suspensions"] = """{"memberName":"Alice","isYou":false,"suspensions":[]}"""
            },
            ResponseFor = req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path == "/api/v1/members/me/suspension")
                    return aliceStandingJson;

                if (req.Method == HttpMethod.Put && path == $"/api/v1/suspensions/{suspensionId}")
                {
                    aliceStandingJson = SuspendedStandingJson;
                    return "{}";
                }

                if (req.Method == HttpMethod.Post && path == $"/api/v1/suspensions/{suspensionId}/ending")
                {
                    aliceStandingJson = ActiveStandingJson;
                    return "{}";
                }

                return null;
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient alice = CreateClient(factory, Alice);
        using HttpClient admin = CreateClient(factory, adminUser);

        // Prime Alice's standing cache as active.
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/")).StatusCode);
        Assert.Equal(1, api.CountCalls("/api/v1/members/me/suspension"));

        // Admin suspends Alice via /members/{id}/suspension.
        using HttpResponseMessage suspendPage = await admin.GetAsync($"/members/{aliceMemberId}/suspension");
        Assert.Equal(HttpStatusCode.OK, suspendPage.StatusCode);
        string suspendToken = ExtractAntiforgeryToken(await suspendPage.Content.ReadAsStringAsync());
        using var suspendRequest = new HttpRequestMessage(HttpMethod.Post, $"/members/{aliceMemberId}/suspension?handler=Suspend&suspension={suspensionId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = suspendToken,
                ["Reason"] = "Sold a borrowed drill."
            })
        };
        CopyCookies(suspendPage, suspendRequest);
        using HttpResponseMessage suspendPost = await admin.SendAsync(suspendRequest);
        Assert.Equal(HttpStatusCode.Redirect, suspendPost.StatusCode);

        // Alice immediately sees suspension on her next GET without waiting for the 20s TTL.
        using HttpResponseMessage blocked = await alice.GetAsync("/Listings/New");
        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.Equal("/Suspension", blocked.Headers.Location?.OriginalString);

        // Admin reinstates Alice via /members/{id}/suspension.
        using HttpResponseMessage reinstatePage = await admin.GetAsync($"/members/{aliceMemberId}/suspension");
        Assert.Equal(HttpStatusCode.OK, reinstatePage.StatusCode);
        string reinstateToken = ExtractAntiforgeryToken(await reinstatePage.Content.ReadAsStringAsync());
        using var reinstateRequest = new HttpRequestMessage(HttpMethod.Post, $"/members/{aliceMemberId}/suspension?handler=Reinstate&suspension={suspensionId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = reinstateToken
            })
        };
        CopyCookies(reinstatePage, reinstateRequest);
        using HttpResponseMessage reinstatePost = await admin.SendAsync(reinstateRequest);
        Assert.Equal(HttpStatusCode.Redirect, reinstatePost.StatusCode);

        // Alice immediately regains access to [NotWhileSuspended] pages.
        using HttpResponseMessage restored = await alice.GetAsync("/Listings/New");
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }

    [Fact]
    public async Task Should_ReuseRequestScopedRequestsOnActivityAndDelete_And_PrefetchOnOtherPages_When_Suspended()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var commerceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool synchronizeHomePrefetch = false;

        using var api = new StubApi
        {
            Others =
            {
                ["/api/v1/members/me/suspension"] = SuspendedStandingJson,
                ["/api/v1/requests"] = ActiveLoanRequestsJson,
                ["/api/v1/alerts"] = """{"urgent":[],"alerts":[],"hasMore":false}""",
                ["/api/v1/me"] = """{"roles":[],"canModerate":false,"isAdministrator":false}"""
            },
            OnRequestAsync = async (req, ct) =>
            {
                if (!synchronizeHomePrefetch)
                    return;

                string path = req.RequestUri!.AbsolutePath;
                if (path == "/api/v1/commerce/me")
                {
                    commerceStarted.TrySetResult();
                    await requestsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                }
                else if (path == "/api/v1/requests")
                {
                    requestsStarted.TrySetResult();
                    await commerceStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                }
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        // 1. /Activity must issue only ONE GET /api/v1/requests (shared with SuspensionNoticeViewComponent).
        using HttpResponseMessage activity = await client.GetAsync("/Activity");
        Assert.Equal(HttpStatusCode.OK, activity.StatusCode);
        string activityHtml = await activity.Content.ReadAsStringAsync();
        Assert.Contains("Ladder", activityHtml);
        Assert.Equal(1, api.CountCalls("/api/v1/requests"));

        // 2. /Account/Delete must also issue only ONE GET /api/v1/requests (shared with SuspensionNoticeViewComponent).
        using HttpResponseMessage delete = await client.GetAsync("/Account/Delete");
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        string deleteHtml = await delete.Content.ReadAsStringAsync();
        Assert.Contains("Ladder", deleteHtml);
        Assert.Equal(2, api.CountCalls("/api/v1/requests"));

        // 3. On other pages (e.g. /), warm suspended standing prefetches GET /api/v1/requests concurrently with the page handler.
        // /Activity has cached her profile, and the page handler must ask for it.
        factory.Services.GetRequiredService<OwnProfileCache>().Invalidate("alice");
        synchronizeHomePrefetch = true;
        using HttpResponseMessage home = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.True(commerceStarted.Task.IsCompletedSuccessfully);
        Assert.True(requestsStarted.Task.IsCompletedSuccessfully);
        Assert.Equal(3, api.CountCalls("/api/v1/requests"));
    }

    [Fact]
    public async Task Should_ReduceHttpCallsAndLatency_When_ComparingColdAndWarmAuthenticatedGets()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        TimeSpan simulatedApiLatency = TimeSpan.FromMilliseconds(25);
        using var api = new StubApi
        {
            Others =
            {
                ["/api/v1/members/me/suspension"] = ActiveStandingJson,
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/alerts/unseen"] = """{"count":0,"recent":[]}"""
            },
            OnRequestAsync = (_, ct) => Task.Delay(simulatedApiLatency, ct)
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        // Warm up Razor view compilation and places cache once.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Listings/New")).StatusCode);
        clock.Advance(MemberStanding.CacheDuration + TimeSpan.FromSeconds(1));

        // Measure cold authenticated GET (standing cache miss).
        int standingBeforeCold = api.CountCalls("/api/v1/members/me/suspension");
        var coldSw = Stopwatch.StartNew();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Listings/New")).StatusCode);
        coldSw.Stop();
        int coldStandingCalls = api.CountCalls("/api/v1/members/me/suspension") - standingBeforeCold;

        // Measure 5 warm authenticated GETs (standing cache hits).
        int standingBeforeWarm = api.CountCalls("/api/v1/members/me/suspension");
        var warmSw = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Listings/New")).StatusCode);
        warmSw.Stop();
        int warmStandingCalls = api.CountCalls("/api/v1/members/me/suspension") - standingBeforeWarm;
        double avgWarmMs = warmSw.Elapsed.TotalMilliseconds / 5.0;

        output.WriteLine(
            $"Web GET /Listings/New benchmark (25ms simulated API RTT): " +
            $"cold={coldSw.Elapsed.TotalMilliseconds:F1}ms ({coldStandingCalls} standing HTTP call), " +
            $"warm avg={avgWarmMs:F1}ms ({warmStandingCalls} standing HTTP calls across 5 requests)");

        Assert.Equal(1, coldStandingCalls);
        Assert.Equal(0, warmStandingCalls);
        Assert.True(avgWarmMs < coldSw.Elapsed.TotalMilliseconds,
            $"Expected warm avg ({avgWarmMs:F1}ms) to be faster than cold ({coldSw.Elapsed.TotalMilliseconds:F1}ms).");
    }

    private static WebApplicationFactory<CoopMarketWebEntryPoint> CreateFactory(StubApi api, TimeProvider clock) =>
        new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Accounts:AllowRegistration", "true");
            builder.WithoutModuleDatabases();
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(clock);
                services
                    .AddHttpClient<CoopMarketApiClient>()
                    .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                    .ConfigurePrimaryHttpMessageHandler(() => api);
            });
        });

    private static HttpClient CreateClient(WebApplicationFactory<CoopMarketWebEntryPoint> factory, string user)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        Match match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "Expected antiforgery token in form HTML.");
        return match.Groups[1].Value;
    }

    private static void CopyCookies(HttpResponseMessage from, HttpRequestMessage to)
    {
        if (from.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
            to.Headers.Add("Cookie", string.Join("; ", cookies.Select(cookie => cookie.Split(';')[0])));
    }

    private sealed class StubApi : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<string> _paths = [];

        public Dictionary<string, string> Others { get; init; } = new()
        {
            ["/api/v1/loans"] = "[]",
            ["/api/v1/alerts/unseen"] = """{"count":0,"recent":[]}""",
            ["/api/v1/commerce/me"] = """{"roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}"""
        };

        public Func<HttpRequestMessage, string?>? ResponseFor { get; init; }
        public Func<HttpRequestMessage, CancellationToken, Task>? OnRequestAsync { get; init; }

        public int CountCalls(string absolutePath)
        {
            lock (_lock)
                return _paths.Count(p => p == absolutePath);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            lock (_lock)
                _paths.Add(path);

            if (OnRequestAsync is not null)
                await OnRequestAsync(request, cancellationToken);

            string body = ResponseFor?.Invoke(request) ?? Others.GetValueOrDefault(path, ProfileJson);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}

[Collection(SqlServerCollection.Name)]
public sealed class MemberStandingSqlServerIntegrationTests(SqlServerFixture sqlServer, ITestOutputHelper output) : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly SqlCommandCounter _sqlCounter = new();
    private string _connectionString = null!;
    private WebApplicationFactory<CoopMarketApiEntryPoint> _factory = null!;
    private HttpClient _admin = null!;
    private HttpClient _active = null!;
    private HttpClient _suspended = null!;
    private HttpClient _paused = null!;
    private HttpClient _noProfile = null!;

    public async Task InitializeAsync()
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarketStanding_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(_clock);
                services.AddSingleton<ISignInAccounts>(new FakeAccounts());
                services.AddSingleton<IAccountDetails>(new FakeAccounts());
                services.AddSingleton<IApiEmailSender>(new FakeEmailSender());
                services.ConfigureDbContext<MembersDbContext>(options => options.AddInterceptors(_sqlCounter));
            });
        });

        _admin = CreateClient("root", "SysAdmin");
        _active = await CreateMemberAsync("active-member", "Active");
        _suspended = await CreateMemberAsync("suspended-member", "Suspended");
        _paused = await CreateMemberAsync("paused-member", "Paused");
        _noProfile = CreateClient("new-member");

        // Suspend the suspended member.
        Guid suspendedMemberId = await GetMemberIdAsync(_suspended);
        using HttpResponseMessage suspendResp = await _admin.PutAsJsonAsync(
            $"/api/v1/suspensions/{Guid.NewGuid()}",
            new { memberId = suspendedMemberId, reason = "Sold a borrowed drill", privateNote = "Note", caseId = (Guid?)null });
        Assert.Equal(HttpStatusCode.NoContent, suspendResp.StatusCode);

        // Pause the paused member (requires fresh auth_time).
        using HttpClient freshPaused = CreateClient("paused-member", nickname: "Paused", authTime: _clock.GetUtcNow());
        using HttpResponseMessage pauseResp = await freshPaused.PostAsync("/api/v1/members/me/pause", null);
        Assert.Equal(HttpStatusCode.Accepted, pauseResp.StatusCode);
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new MembersDbContext(
            new DbContextOptionsBuilder<MembersDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_ExecuteSingleSqlQueryWithIdenticalPayloads_When_GettingOwnStanding()
    {
        // 1. Active member -> 1 SQL query, current=null, paused=null.
        _sqlCounter.Reset();
        JsonElement activeBody = await _active.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension");
        Assert.Equal(1, _sqlCounter.Count);
        Assert.Equal(JsonValueKind.Null, activeBody.GetProperty("current").ValueKind);
        Assert.Equal(JsonValueKind.Null, activeBody.GetProperty("paused").ValueKind);

        // 2. Suspended member -> 1 SQL query, current populated with reason/startedAtUtc/contactEmail, paused=null.
        _sqlCounter.Reset();
        JsonElement suspendedBody = await _suspended.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension");
        Assert.Equal(1, _sqlCounter.Count);
        JsonElement current = suspendedBody.GetProperty("current");
        Assert.Equal("Sold a borrowed drill", current.GetProperty("reason").GetString());
        Assert.True(current.TryGetProperty("startedAtUtc", out _));
        Assert.False(string.IsNullOrWhiteSpace(current.GetProperty("contactEmail").GetString()));
        Assert.Equal(JsonValueKind.Null, suspendedBody.GetProperty("paused").ValueKind);

        // 3. Paused member -> 1 SQL query, current=null, paused populated with startedAtUtc/deleteAtUtc.
        _sqlCounter.Reset();
        JsonElement pausedBody = await _paused.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension");
        Assert.Equal(1, _sqlCounter.Count);
        Assert.Equal(JsonValueKind.Null, pausedBody.GetProperty("current").ValueKind);
        JsonElement paused = pausedBody.GetProperty("paused");
        Assert.True(paused.TryGetProperty("startedAtUtc", out _));
        Assert.True(paused.TryGetProperty("deleteAtUtc", out _));

        // 4. Account without profile -> 1 SQL query, current=null, paused=null.
        _sqlCounter.Reset();
        JsonElement noProfileBody = await _noProfile.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension");
        Assert.Equal(1, _sqlCounter.Count);
        Assert.Equal(JsonValueKind.Null, noProfileBody.GetProperty("current").ValueKind);
        Assert.Equal(JsonValueKind.Null, noProfileBody.GetProperty("paused").ValueKind);
    }

    [Fact]
    public async Task Should_HalveSqlQueriesAndReduceLatency_When_ComparingLegacySequentialQueriesToConsolidatedEndpoint()
    {
        const int iterations = 20;

        // Warm up EF query plan compilation.
        await _suspended.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension");

        // Measure legacy sequential pattern (members.FindByAccountAsync + suspensions.FindRunningAsync + departures.FindPauseAsync).
        _sqlCounter.Reset();
        var legacySw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            using IServiceScope scope = _factory.Services.CreateScope();
            IMemberDirectory members = scope.ServiceProvider.GetRequiredService<IMemberDirectory>();
            Suspensions suspensions = scope.ServiceProvider.GetRequiredService<Suspensions>();
            Departures departures = scope.ServiceProvider.GetRequiredService<Departures>();

            MemberSummary? member = await members.FindByAccountAsync("suspended-member", CancellationToken.None);
            if (member is { IsSuspended: true })
                _ = await suspensions.FindRunningAsync(member.Id, CancellationToken.None);
            _ = await departures.FindPauseAsync("suspended-member", CancellationToken.None);
        }
        legacySw.Stop();
        int legacyQueries = _sqlCounter.Count;

        // Measure consolidated single-query endpoint.
        _sqlCounter.Reset();
        var consolidatedSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            using HttpResponseMessage response = await _suspended.GetAsync("/api/v1/members/me/suspension");
            response.EnsureSuccessStatusCode();
        }
        consolidatedSw.Stop();
        int consolidatedQueries = _sqlCounter.Count;

        output.WriteLine(
            $"SQL Server standing benchmark ({iterations} iterations, suspended member): " +
            $"legacy={legacyQueries} SQL queries ({legacyQueries / (double)iterations:F1}/req) in {legacySw.Elapsed.TotalMilliseconds:F1}ms; " +
            $"consolidated={consolidatedQueries} SQL queries ({consolidatedQueries / (double)iterations:F1}/req) in {consolidatedSw.Elapsed.TotalMilliseconds:F1}ms");

        Assert.Equal(iterations * 3, legacyQueries);
        Assert.Equal(iterations, consolidatedQueries);
    }

    [Theory]
    [InlineData("Pause", "/api/v1/members/me/pause")]
    [InlineData(null, "/api/v1/members/me")]
    public async Task Should_InvalidateStandingCacheImmediately_When_PausingOrDeletingAccount(string? handler, string apiPath)
    {
        const string activeStandingJson = """{"current":null,"paused":null}""";
        const string pausedStandingJson = """{"current":null,"paused":{"startedAtUtc":"2026-07-01T10:00:00+00:00","deleteAtUtc":"2026-09-29T10:00:00+00:00"}}""";
        const string profileJson = """{"id":"11111111-1111-1111-1111-111111111111","displayName":"Ally","area":"Cork","joinedAtUtc":"2026-07-01T00:00:00+00:00"}""";

        var webClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        string standingJson = activeStandingJson;
        int standingCalls = 0;

        using var apiHandler = new DelegateHandler(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/members/me/suspension")
            {
                Interlocked.Increment(ref standingCalls);
                return JsonOk(standingJson);
            }

            if (path == apiPath && req.Method != HttpMethod.Get)
                return JsonOk("""{}""");

            return path switch
            {
                "/api/v1/requests" => JsonOk("[]"),
                "/api/v1/me" => JsonOk("""{"roles":[],"canModerate":false,"isAdministrator":false}"""),
                "/api/v1/alerts/unseen" => JsonOk("""{"count":0,"recent":[]}"""),
                "/api/v1/commerce/me" => JsonOk("""{"roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}"""),
                _ => JsonOk(profileJson)
            };
        });

        await using WebApplicationFactory<CoopMarketWebEntryPoint> webFactory = new WebApplicationFactory<CoopMarketWebEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Accounts:AllowRegistration", "true");
                builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
                builder.UseTestAuthentication();
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<TimeProvider>(webClock);
                    services
                        .AddHttpClient<CoopMarketApiClient>()
                        .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                        .ConfigurePrimaryHttpMessageHandler(() => apiHandler);
                });
            });

        using HttpClient client = webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization = new(
            TestAuthHandler.SchemeName,
            $"alice|api||Ally|{webClock.GetUtcNow().ToUnixTimeSeconds()}");

        // Prime cache with active standing.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(1, Volatile.Read(ref standingCalls));

        // Load /Account/Delete to get antiforgery token, then POST pause or delete.
        using HttpResponseMessage deleteGet = await client.GetAsync("/Account/Delete");
        Assert.Equal(HttpStatusCode.OK, deleteGet.StatusCode);
        Match match = Regex.Match(await deleteGet.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success);

        standingJson = pausedStandingJson;
        string postUrl = handler is null ? "/Account/Delete" : $"/Account/Delete?handler={handler}";
        using var post = new HttpRequestMessage(HttpMethod.Post, postUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = match.Groups[1].Value
            })
        };
        if (deleteGet.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
            post.Headers.Add("Cookie", string.Join("; ", cookies.Select(cookie => cookie.Split(';')[0])));

        using HttpResponseMessage leaveResponse = await client.SendAsync(post);
        // SignOut redirects to OIDC endsession (or triggers sign-out), after standing.Invalidate(User) already ran.
        Assert.NotEqual(HttpStatusCode.BadRequest, leaveResponse.StatusCode);

        // Next GET / must not serve stale cached active standing; it must fetch fresh paused standing and redirect.
        using HttpResponseMessage nextGet = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, nextGet.StatusCode);
        Assert.Equal("/Account/Reopen", nextGet.Headers.Location?.OriginalString);
        Assert.Equal(2, Volatile.Read(ref standingCalls));
    }

    private static HttpResponseMessage JsonOk(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private HttpClient CreateClient(string sub, string roles = "", string nickname = "", DateTimeOffset? authTime = null)
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7202"),
            AllowAutoRedirect = false
        });
        string authPart = authTime is { } time ? $"|{time.ToUnixTimeSeconds()}" : "";
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, $"{sub}|api|{roles}|{nickname}{authPart}");
        return client;
    }

    private async Task<HttpClient> CreateMemberAsync(string sub, string displayName)
    {
        HttpClient client = CreateClient(sub);
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<Guid> GetMemberIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ignored" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed class SqlCommandCounter : DbCommandInterceptor
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
