using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class UnseenAlertsTests
{
    private const string TwoAlertsJson = """{"count":2,"recent":[]}""";
    private const string FiveAlertsJson = """{"count":5,"recent":[]}""";
    private const string ZeroAlertsJson = """{"count":0,"recent":[]}""";

    [Fact]
    public async Task Should_CacheSummaryPerMemberWithinTtl_When_GetSummaryCalled()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        string payload = TwoAlertsJson;
        int calls = 0;

        using var http = CreateClient(request =>
        {
            Assert.Equal("/api/v1/alerts/unseen", request.RequestUri?.AbsolutePath);
            Interlocked.Increment(ref calls);
            return JsonResponse(payload);
        });
        var api = new CoopMarketApiClient(http);

        // Request 1 (cold): fetches from API and caches for Alice.
        var firstRequest = new UnseenAlerts(api, cache, clock);
        UnseenSummary first = await firstRequest.GetSummaryAsync(ContextFor("alice", "Alice"));
        Assert.Equal(2, first.Count);
        Assert.Equal(1, calls);

        // Request 2 (warm, new scoped instance): served from IMemoryCache with zero API calls.
        payload = FiveAlertsJson;
        var secondRequest = new UnseenAlerts(api, cache, clock);
        UnseenSummary second = await secondRequest.GetSummaryAsync(ContextFor("alice", "Alice"));
        Assert.Equal(2, second.Count);
        Assert.Equal(1, calls);

        // Different member gets an isolated cache entry.
        var bobRequest = new UnseenAlerts(api, cache, clock);
        UnseenSummary bobSummary = await bobRequest.GetSummaryAsync(ContextFor("bob", "Bob"));
        Assert.Equal(5, bobSummary.Count);
        Assert.Equal(2, calls);

        // Advancing past TTL triggers a fresh API fetch for Alice.
        clock.Advance(UnseenAlerts.CacheDuration + TimeSpan.FromSeconds(1));
        var afterExpiry = new UnseenAlerts(api, cache, clock);
        UnseenSummary refreshed = await afterExpiry.GetSummaryAsync(ContextFor("alice", "Alice"));
        Assert.Equal(5, refreshed.Count);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("Cache-Control", "no-cache")]
    [InlineData("Cache-Control", "max-age=0")]
    [InlineData("Pragma", "no-cache")]
    public async Task Should_BypassCache_When_NoCacheHeaderSent(string headerName, string headerValue)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        string payload = TwoAlertsJson;
        int calls = 0;

        using var http = CreateClient(_ =>
        {
            Interlocked.Increment(ref calls);
            return JsonResponse(payload);
        });
        var api = new CoopMarketApiClient(http);

        var warm = new UnseenAlerts(api, cache, clock);
        Assert.Equal(2, await warm.GetCountAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // Bypass header fetches fresh summary once per request and updates the cache.
        payload = FiveAlertsJson;
        HttpContext bypassContext = ContextFor("alice", "Alice");
        bypassContext.Request.Headers.Append(headerName, headerValue);
        var bypass = new UnseenAlerts(api, cache, clock);
        Assert.Equal(5, await bypass.GetCountAsync(bypassContext));
        Assert.Equal(5, (await bypass.GetSummaryAsync(bypassContext)).Count);
        Assert.Equal(2, calls);

        // Next normal request within TTL sees the refreshed cached value without calling API.
        payload = ZeroAlertsJson;
        var next = new UnseenAlerts(api, cache, clock);
        Assert.Equal(5, await next.GetCountAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_PreventStaleWrite_When_InvalidatedDuringInFlightFetch()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var firstFetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstFetch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;

        using var http = CreateAsyncClient(async (_, cancellationToken) =>
        {
            int attempt = Interlocked.Increment(ref calls);
            if (attempt == 1)
            {
                firstFetchStarted.TrySetResult();
                await releaseFirstFetch.Task.WaitAsync(cancellationToken);
                return JsonResponse(FiveAlertsJson);
            }

            return JsonResponse(ZeroAlertsJson);
        });
        var api = new CoopMarketApiClient(http);

        HttpContext context = ContextFor("alice", "Alice");
        var reader = new UnseenAlerts(api, cache, clock);
        Task<UnseenSummary> inFlightRead = reader.GetSummaryAsync(context);
        await firstFetchStarted.Task;

        // While the first fetch is in flight, the member marks alerts seen and invalidates the cache.
        var mutator = new UnseenAlerts(api, cache, clock);
        mutator.Invalidate(context.User);

        // Letting the stale in-flight fetch finish must NOT repopulate IMemoryCache.
        releaseFirstFetch.SetResult();
        Assert.Equal(5, (await inFlightRead).Count);

        var nextRequest = new UnseenAlerts(api, cache, clock);
        Assert.Equal(0, await nextRequest.GetCountAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_SkipPrefetch_When_CachedOrUnauthenticated()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        int calls = 0;

        using var http = CreateClient(_ =>
        {
            Interlocked.Increment(ref calls);
            return JsonResponse(TwoAlertsJson);
        });
        var api = new CoopMarketApiClient(http);

        // Unauthenticated user does not trigger a prefetch.
        var unauthenticated = new UnseenAlerts(api, cache, clock);
        unauthenticated.Prefetch(new DefaultHttpContext());
        Assert.Equal(0, calls);

        // Authenticated user without a display name (nickname) does not trigger a prefetch.
        var withoutDisplayName = new UnseenAlerts(api, cache, clock);
        withoutDisplayName.Prefetch(ContextFor("alice", nickname: null));
        Assert.Equal(0, calls);

        // Prime cache for Alice.
        var primer = new UnseenAlerts(api, cache, clock);
        Assert.Equal(2, await primer.GetCountAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // Warm cache skips prefetch without issuing an API call.
        var warm = new UnseenAlerts(api, cache, clock);
        warm.Prefetch(ContextFor("alice", "Alice"));
        Assert.Equal(2, await warm.GetCountAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    public async Task Should_ReturnEmptyWithoutCaching_When_FetchTimesOutOrFails(string failure)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        int calls = 0;

        using var http = CreateAsyncClient(async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                return failure switch
                {
                    "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    "unreachable" => throw new HttpRequestException(),
                    _ => await DelayUntilCancelled(cancellationToken)
                };
            }

            return JsonResponse(TwoAlertsJson);
        });
        var api = new CoopMarketApiClient(http);

        UnseenSummary first = await new UnseenAlerts(api, cache, clock).GetSummaryAsync(ContextFor("alice", "Alice"));
        Assert.Equal(UnseenSummary.Empty, first);
        Assert.Equal(1, calls);

        // Next request must retry and retrieve the real count rather than a cached empty summary.
        UnseenSummary second = await new UnseenAlerts(api, cache, clock).GetSummaryAsync(ContextFor("alice", "Alice"));
        Assert.Equal(2, second.Count);
        Assert.Equal(2, calls);
    }

    private static async Task<HttpResponseMessage> DelayUntilCancelled(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return JsonResponse(ZeroAlertsJson);
    }

    private static DefaultHttpContext ContextFor(string sub, string? nickname)
    {
        var claims = new List<Claim> { new("sub", sub) };
        if (nickname is not null)
            claims.Add(new Claim("nickname", nickname));

        return new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
        };
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler((request, _) => Task.FromResult(respond(request)))) { BaseAddress = new Uri("https://coopmarket.test") };

    private static HttpClient CreateAsyncClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) =>
        new(new StubHandler(respond)) { BaseAddress = new Uri("https://coopmarket.test") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
