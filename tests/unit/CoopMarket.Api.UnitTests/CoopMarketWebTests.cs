using System.Net;
using System.Text;
using System.Text.Json;
using CoopMarket.Api.Places;
using CoopMarket.Web.Pages.Account;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class CoopMarketWebTests
{
    [Theory]
    [InlineData("/Account/Profile", "/Account/Profile")]
    [InlineData(null, "/")]
    [InlineData("https://example.com", "/")]
    [InlineData("//example.com", "/")]
    public void Should_ChallengeWithLocalRedirect_When_Login(string? url, string expected)
    {
        var model = new LoginModel { Url = Urls() };
        var result = Assert.IsType<ChallengeResult>(model.OnGet(url));
        Assert.Equal("OpenIdConnect", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal(expected, result.Properties!.RedirectUri);
    }

    [Theory]
    [InlineData("/listings/1?place=Cork", "/listings/1?place=Cork")]
    [InlineData(null, "/")]
    [InlineData("//example.com", "/")]
    public void Should_AskTheSignInServerForItsForm_When_Register(string? url, string expected)
    {
        var result = Assert.IsType<ChallengeResult>(new RegisterModel { Url = Urls() }.OnGet(url));
        Assert.Equal("OpenIdConnect", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal("create", result.Properties!.GetParameter<string>("prompt"));
        Assert.Equal(expected, result.Properties.RedirectUri);
    }

    [Theory]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    [InlineData("status")]
    [InlineData("null")]
    public async Task Should_ReturnNoProfile_When_TheApiGivesNone(string failure)
    {
        using var http = Client(_ => failure switch
        {
            "unreachable" => throw new HttpRequestException(),
            "timeout" => throw new TaskCanceledException(),
            "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null") }
        });

        Assert.Null((await new CoopMarketApiClient(http).EnsureOwnProfileAsync("Ally", CancellationToken.None)).Value);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var http = Client(_ => throw new OperationCanceledException(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new CoopMarketApiClient(http).EnsureOwnProfileAsync("Ally", cts.Token));
    }

    [Fact]
    public async Task Should_CachePlacesWithinTtl_When_GetPlacesIsCalledRepeatedly()
    {
        string[] expectedPlaces = [.. new PlaceDirectory().Names];
        string payload = JsonSerializer.Serialize(expectedPlaces);
        int requestCount = 0;

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        using var placesCache = new PlacesCache(memoryCache, clock);
        using var http = Client(request =>
        {
            Assert.Equal("/api/v1/places", request.RequestUri?.AbsolutePath);
            Interlocked.Increment(ref requestCount);
            return JsonResponse(payload);
        });

        ApiResult<string[]> first = await new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);
        ApiResult<string[]> second = await new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);

        Assert.Equal(1, requestCount);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(675, first.Value?.Length);
        Assert.Equal(expectedPlaces, first.Value);
        Assert.Equal(expectedPlaces, second.Value);

        clock.Advance(PlacesCache.CacheDuration + TimeSpan.FromSeconds(1));
        ApiResult<string[]> afterExpiry = await new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);

        Assert.Equal(2, requestCount);
        Assert.Equal(HttpStatusCode.OK, afterExpiry.Status);
        Assert.Equal(expectedPlaces, afterExpiry.Value);
    }

    [Fact]
    public async Task Should_CoalesceConcurrentRequests_When_PlacesCacheIsCold()
    {
        string[] expectedPlaces = [.. new PlaceDirectory().Names];
        string payload = JsonSerializer.Serialize(expectedPlaces);
        int requestCount = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        using var placesCache = new PlacesCache(memoryCache);
        using var http = AsyncClient(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref requestCount);
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return JsonResponse(payload);
        });

        Task<ApiResult<string[]>>[] calls =
            [.. Enumerable.Range(0, 10).Select(_ => new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None))];

        await started.Task;
        release.SetResult();
        ApiResult<string[]>[] results = await Task.WhenAll(calls);

        Assert.Equal(1, requestCount);
        Assert.All(results, result =>
        {
            Assert.Equal(HttpStatusCode.OK, result.Status);
            Assert.Equal(expectedPlaces, result.Value);
        });
    }

    [Fact]
    public async Task Should_ReleaseLockCleanlyForWaitingCaller_When_FirstCallerCancels()
    {
        string payload = JsonSerializer.Serialize(new[] { "Cork, Co. Cork", "Dublin, Co. Dublin" });
        int requestCount = 0;
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        using var placesCache = new PlacesCache(memoryCache);
        using var http = AsyncClient(async (_, cancellationToken) =>
        {
            int attempt = Interlocked.Increment(ref requestCount);
            if (attempt == 1)
            {
                firstStarted.TrySetResult();
                await firstBlocked.Task.WaitAsync(cancellationToken);
            }

            return JsonResponse(payload);
        });

        using var firstCts = new CancellationTokenSource();
        Task<ApiResult<string[]>> firstCall = new CoopMarketApiClient(http, placesCache).GetPlacesAsync(firstCts.Token);
        await firstStarted.Task;

        Task<ApiResult<string[]>> secondCall = new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);
        firstCts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstCall);
        ApiResult<string[]> secondResult = await secondCall;

        Assert.Equal(2, requestCount);
        Assert.Equal(HttpStatusCode.OK, secondResult.Status);
        Assert.NotNull(secondResult.Value);
        Assert.Equal(["Cork, Co. Cork", "Dublin, Co. Dublin"], secondResult.Value);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    [InlineData("null")]
    public async Task Should_NotCacheFailedResponses_When_GetPlacesFails(string failure)
    {
        string payload = JsonSerializer.Serialize(new[] { "Cork, Co. Cork", "Galway, Co. Galway" });
        int requestCount = 0;

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        using var placesCache = new PlacesCache(memoryCache);
        using var http = Client(_ =>
        {
            if (Interlocked.Increment(ref requestCount) == 1)
                return failure switch
                {
                    "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    "unreachable" => throw new HttpRequestException(),
                    "timeout" => throw new TaskCanceledException(),
                    _ => JsonResponse("null")
                };

            return JsonResponse(payload);
        });

        ApiResult<string[]> failed = await new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);
        ApiResult<string[]> recovered = await new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);
        ApiResult<string[]> cached = await new CoopMarketApiClient(http, placesCache).GetPlacesAsync(CancellationToken.None);

        Assert.Null(failed.Value);
        Assert.Equal(failure switch
        {
            "status" => HttpStatusCode.ServiceUnavailable,
            "null" => HttpStatusCode.OK,
            _ => (HttpStatusCode?)null
        }, failed.Status);

        Assert.Equal(2, requestCount);
        Assert.Equal(HttpStatusCode.OK, recovered.Status);
        Assert.NotNull(recovered.Value);
        Assert.Equal(["Cork, Co. Cork", "Galway, Co. Galway"], recovered.Value);
        Assert.Equal(HttpStatusCode.OK, cached.Status);
        Assert.NotNull(cached.Value);
        Assert.Equal(["Cork, Co. Cork", "Galway, Co. Galway"], cached.Value);
    }

    private static UrlHelper Urls() => new(new ActionContext { RouteData = new Microsoft.AspNetCore.Routing.RouteData() });

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler((request, _) => Task.FromResult(respond(request)))) { BaseAddress = new Uri("https://coopmarket.test") };

    private static HttpClient AsyncClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) =>
        new(new StubHandler(respond)) { BaseAddress = new Uri("https://coopmarket.test") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
