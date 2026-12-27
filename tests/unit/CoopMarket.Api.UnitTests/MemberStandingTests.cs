using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberStandingTests
{
    private const string ActiveJson = """{"current":null,"paused":null}""";
    private const string SuspendedJson = """{"current":{"reason":"Sold a borrowed drill","startedAtUtc":"2026-07-01T10:00:00+00:00","contactEmail":"support@coopmarket.test"},"paused":null}""";
    private const string PausedJson = """{"current":null,"paused":{"startedAtUtc":"2026-07-01T10:00:00+00:00","deleteAtUtc":"2026-09-29T10:00:00+00:00"}}""";

    [Fact]
    public async Task Should_CacheStandingPerMemberWithinTtl_And_RefreshAfterExpiry()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        string payload = ActiveJson;
        int calls = 0;

        using var http = CreateClient(_ =>
        {
            Interlocked.Increment(ref calls);
            return JsonResponse(payload);
        });
        var api = new CoopMarketApiClient(http);

        // Request 1 (cold): hits API and caches standing for Alice.
        var firstRequest = new MemberStanding(api, cache, clock);
        Assert.Null(await firstRequest.FindPauseAsync(ContextFor("alice", "Alice")));
        Assert.Null(await firstRequest.FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // Request 2 (warm, new scoped instance): serves from IMemoryCache with zero HTTP calls.
        payload = SuspendedJson;
        var secondRequest = new MemberStanding(api, cache, clock);
        Assert.Null(await secondRequest.FindPauseAsync(ContextFor("alice", "Alice")));
        Assert.Null(await secondRequest.FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // Different member has an isolated cache entry.
        var bobRequest = new MemberStanding(api, cache, clock);
        SuspensionNoticeDto? bobSuspension = await bobRequest.FindSuspensionAsync(ContextFor("bob", "Bob"));
        Assert.NotNull(bobSuspension);
        Assert.Equal("Sold a borrowed drill", bobSuspension.Reason);
        Assert.True(bobRequest.IsKnownSuspended(ContextFor("bob", "Bob")));
        Assert.Equal(2, calls);

        // Advancing past TTL triggers a fresh API fetch for Alice.
        clock.Advance(MemberStanding.CacheDuration + TimeSpan.FromSeconds(1));
        var afterExpiry = new MemberStanding(api, cache, clock);
        SuspensionNoticeDto? aliceSuspension = await afterExpiry.FindSuspensionAsync(ContextFor("alice", "Alice"));
        Assert.NotNull(aliceSuspension);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("Cache-Control", "no-cache")]
    [InlineData("Cache-Control", "max-age=0")]
    [InlineData("Pragma", "no-cache")]
    public async Task Should_BypassCacheAndRefresh_When_NoCacheHeaderSent(string headerName, string headerValue)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        string payload = ActiveJson;
        int calls = 0;

        using var http = CreateClient(_ =>
        {
            Interlocked.Increment(ref calls);
            return JsonResponse(payload);
        });
        var api = new CoopMarketApiClient(http);

        var warm = new MemberStanding(api, cache, clock);
        Assert.Null(await warm.FindPauseAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // Bypass header fetches fresh standing once per request and updates the cache.
        payload = PausedJson;
        HttpContext bypassContext = ContextFor("alice", "Alice");
        bypassContext.Request.Headers.Append(headerName, headerValue);
        var bypass = new MemberStanding(api, cache, clock);
        Assert.NotNull(await bypass.FindPauseAsync(bypassContext));
        // Second call on the same request reuses per-request task without a duplicate API call.
        Assert.Null(await bypass.FindSuspensionAsync(bypassContext));
        Assert.Equal(2, calls);

        // Next normal request within TTL sees the refreshed cached value without calling API.
        payload = ActiveJson;
        var next = new MemberStanding(api, cache, clock);
        Assert.NotNull(await next.FindPauseAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_InvalidateImmediately_And_PreventStaleWriteFromInFlightFetch()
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
                return JsonResponse(PausedJson);
            }

            return JsonResponse(ActiveJson);
        });
        var api = new CoopMarketApiClient(http);

        HttpContext context = ContextFor("alice", "Alice");
        var reader = new MemberStanding(api, cache, clock);
        Task<PauseNoticeDto?> inFlightRead = reader.FindPauseAsync(context);
        await firstFetchStarted.Task;

        // While the first read is in flight, the member reopens and invalidates standing.
        var mutator = new MemberStanding(api, cache, clock);
        mutator.Invalidate(context.User);

        // Let the stale in-flight read complete; it must NOT repopulate IMemoryCache.
        releaseFirstFetch.SetResult();
        Assert.NotNull(await inFlightRead);

        var nextRequest = new MemberStanding(api, cache, clock);
        Assert.Null(await nextRequest.FindPauseAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_RefreshCacheOnSuccess_And_NotCacheFailure_When_RefreshAsyncCalled()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        int calls = 0;
        Func<HttpResponseMessage> nextResponse = () => JsonResponse(ActiveJson);

        using var http = CreateClient(_ =>
        {
            Interlocked.Increment(ref calls);
            return nextResponse();
        });
        var api = new CoopMarketApiClient(http);

        // Prime cache with Active.
        Assert.Null(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // RefreshAsync bypasses cache and updates it with Suspended.
        nextResponse = () => JsonResponse(SuspendedJson);
        var refreshRequest = new MemberStanding(api, cache, clock);
        OwnSuspensionDto? refreshed = await refreshRequest.RefreshAsync(ContextFor("alice", "Alice"), CancellationToken.None);
        Assert.NotNull(refreshed?.Current);
        Assert.Equal(2, calls);

        // Subsequent request sees the refreshed suspension from cache without calling API.
        Assert.NotNull(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);

        // RefreshAsync failure does not overwrite the cache with null.
        nextResponse = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var failedRefresh = new MemberStanding(api, cache, clock);
        Assert.Null(await failedRefresh.RefreshAsync(ContextFor("alice", "Alice"), CancellationToken.None));
        Assert.Equal(3, calls);

        Assert.NotNull(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    public async Task Should_NotCacheFailuresOrTimeouts_When_StandingFetchFails(string failure)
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

            return JsonResponse(SuspendedJson);
        });
        var api = new CoopMarketApiClient(http);

        Assert.Null(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(1, calls);

        // Next request must retry and see the suspension rather than a cached null.
        Assert.NotNull(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_EvictAllCachedStandingsAndBlockStaleInFlightWrites_When_InvalidateAllCalled()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var otherCache = new MemoryCache(new MemoryCacheOptions());
        int calls = 0;
        var inFlightStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string currentAliceJson = ActiveJson;

        using var http = CreateAsyncClient(async (request, _) =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 3)
            {
                inFlightStarted.TrySetResult();
                await releaseInFlight.Task;
                return JsonResponse(ActiveJson);
            }

            return JsonResponse(currentAliceJson);
        });
        var api = new CoopMarketApiClient(http);

        // Prime both caches with active standing.
        Assert.Null(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Null(await new MemberStanding(api, otherCache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);

        // Admin suspends Alice and invalidates all cached standings in the main cache.
        currentAliceJson = SuspendedJson;
        new MemberStanding(api, cache, clock).InvalidateAll();

        // An independent IMemoryCache instance (e.g. parallel test) is unaffected.
        Assert.Null(await new MemberStanding(api, otherCache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(2, calls);

        // Start a request on the invalidated cache that stalls and returns stale ActiveJson, then invalidate again before it completes.
        Task<SuspensionNoticeDto?> staleRead = new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice"));
        await inFlightStarted.Task;
        new MemberStanding(api, cache, clock).InvalidateAll();
        releaseInFlight.TrySetResult();
        await staleRead;
        Assert.Equal(3, calls);

        // Next request must miss cache (stale write was rejected) and observe the suspension.
        Assert.NotNull(await new MemberStanding(api, cache, clock).FindSuspensionAsync(ContextFor("alice", "Alice")));
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task Should_DeduplicateRequestsWithinSameScope_When_MemberRequestsUsed()
    {
        int calls = 0;
        using var http = CreateClient(request =>
        {
            Assert.Equal("/api/v1/requests", request.RequestUri?.AbsolutePath);
            Interlocked.Increment(ref calls);
            return JsonResponse("[]");
        });
        var api = new CoopMarketApiClient(http);
        var requests = new MemberRequests(api);

        requests.Prefetch(CancellationToken.None);
        ApiResult<RequestSummaryDto[]> first = await requests.GetAllAsync(CancellationToken.None);
        ApiResult<RequestSummaryDto[]> second = await requests.GetAllAsync(CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.NotNull(first.Value);
        Assert.Same(first.Value, second.Value);
    }

    private static async Task<HttpResponseMessage> DelayUntilCancelled(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return JsonResponse(ActiveJson);
    }

    private static DefaultHttpContext ContextFor(string sub, string nickname) =>
        new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", sub),
                new Claim("nickname", nickname)
            ], "Test"))
        };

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
