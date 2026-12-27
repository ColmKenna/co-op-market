using System.Net;
using System.Net.Http.Headers;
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

    [Fact]
    public async Task Should_ReturnCommerceProfile_When_GetCommerceProfileSucceeds()
    {
        Guid businessId = Guid.NewGuid();
        Guid memberId = Guid.NewGuid();
        DateTimeOffset now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var expected = new CommerceProfileDto(
            [CommerceRole.Wholesaler, CommerceRole.Retailer],
            CommerceRole.Wholesaler,
            NeedsBusinessProfile: false,
            new BusinessProfileDto(
                businessId, "West Cork Foods", "hello@westcork.test", false, "IE1234567T",
                "1 Main St", null, "Bantry, Co. Cork", "P75 AB12", true, [], now, now),
            memberId);

        string? capturedPath = null;
        HttpMethod? capturedMethod = null;
        using var http = Client(request =>
        {
            capturedMethod = request.Method;
            capturedPath = request.RequestUri?.PathAndQuery;
            return JsonResponse(JsonSerializer.Serialize(expected));
        });

        ApiResult<CommerceProfileDto> result = await new CoopMarketApiClient(http).GetCommerceProfileAsync(CancellationToken.None);

        Assert.Equal(HttpMethod.Get, capturedMethod);
        Assert.Equal("/api/v1/commerce/me", capturedPath);
        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.NotNull(result.Value);
        Assert.Equal(expected.Roles, result.Value.Roles);
        Assert.Equal(expected.DefaultRole, result.Value.DefaultRole);
        Assert.Equal(businessId, result.Value.Business?.Id);
        Assert.Equal(memberId, result.Value.MemberId);
    }

    [Fact]
    public async Task Should_SendRoleNamesAndDefaultRole_When_SaveCommerceRolesIsCalled()
    {
        string? capturedBody = null;
        string? capturedPath = null;
        HttpMethod? capturedMethod = null;
        var responseProfile = new CommerceProfileDto([CommerceRole.Salesperson], CommerceRole.Salesperson, false, null);

        using var http = AsyncClient(async (request, ct) =>
        {
            capturedMethod = request.Method;
            capturedPath = request.RequestUri?.PathAndQuery;
            capturedBody = await request.Content!.ReadAsStringAsync(ct);
            return JsonResponse(JsonSerializer.Serialize(responseProfile));
        });

        ApiResult<CommerceProfileDto> result = await new CoopMarketApiClient(http).SaveCommerceRolesAsync(
            [CommerceRole.Salesperson, CommerceRole.Customer], CommerceRole.Salesperson, CancellationToken.None);

        Assert.Equal(HttpMethod.Put, capturedMethod);
        Assert.Equal("/api/v1/commerce/me/roles", capturedPath);
        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.NotNull(capturedBody);

        using JsonDocument doc = JsonDocument.Parse(capturedBody);
        string[] sentRoles = [.. doc.RootElement.GetProperty("roles").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Equal(["Salesperson", "Customer"], sentRoles);
        Assert.Equal("Salesperson", doc.RootElement.GetProperty("defaultRole").GetString());
    }

    [Theory]
    [InlineData(null, 1, "/api/v1/commerce/wholesalers?page=1")]
    [InlineData("   ", 2, "/api/v1/commerce/wholesalers?page=2")]
    [InlineData(" Cork & Kerry ", 3, "/api/v1/commerce/wholesalers?query=Cork%20%26%20Kerry&page=3")]
    public async Task Should_FormatWholesalerSearchUrl_When_SearchWholesalersIsCalled(string? query, int page, string expectedPath)
    {
        string? capturedPath = null;
        var expected = new WholesalerSearchDto(
            [new WholesalerDirectoryItemDto(Guid.NewGuid(), "Cork Wholesale", "Cork, Co. Cork", null, null)],
            HasMore: false);

        using var http = Client(request =>
        {
            capturedPath = request.RequestUri?.PathAndQuery;
            return JsonResponse(JsonSerializer.Serialize(expected));
        });

        ApiResult<WholesalerSearchDto> result = await new CoopMarketApiClient(http).SearchWholesalersAsync(
            query, page, CancellationToken.None);

        Assert.Equal(expectedPath, capturedPath);
        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.NotNull(result.Value);
        Assert.Single(result.Value.Wholesalers);
    }

    [Fact]
    public async Task Should_SendAffiliationPayload_When_RequestAffiliationIsCalled()
    {
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        string? capturedPath = null;
        HttpMethod? capturedMethod = null;
        string? capturedBody = null;

        using var http = AsyncClient(async (request, ct) =>
        {
            capturedMethod = request.Method;
            capturedPath = request.RequestUri?.PathAndQuery;
            capturedBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        ApiResult<Done> result = await new CoopMarketApiClient(http).RequestAffiliationAsync(
            affiliationId, businessId, "Covering Munster", CancellationToken.None);

        Assert.Equal(HttpMethod.Put, capturedMethod);
        Assert.Equal($"/api/v1/commerce/affiliations/{affiliationId}", capturedPath);
        Assert.Equal(HttpStatusCode.NoContent, result.Status);
        Assert.Same(Done.Value, result.Value);
        Assert.NotNull(capturedBody);

        using JsonDocument doc = JsonDocument.Parse(capturedBody);
        Assert.Equal(businessId, doc.RootElement.GetProperty("businessId").GetGuid());
        Assert.Equal("Covering Munster", doc.RootElement.GetProperty("note").GetString());
    }

    [Fact]
    public void Should_DisposeContentAndResponse_When_StreamedResponseIsDisposed()
    {
        var content = new TrackingMemoryStream();
        var responseContent = new TrackingByteArrayContent([1, 2, 3]);
        responseContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        responseContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "\"export.zip\"" };

        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = responseContent };
        response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
        response.Headers.CacheControl = new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromMinutes(5) };

        var streamed = new StreamedResponse(HttpStatusCode.OK, response, content);

        Assert.Equal(HttpStatusCode.OK, streamed.Status);
        Assert.Same(content, streamed.Content);
        Assert.Equal("application/zip", streamed.ContentType);
        Assert.Equal("export.zip", streamed.FileName);
        Assert.Equal("\"v1\"", streamed.ETag);
        Assert.Equal("public, max-age=300", streamed.CacheControl);

        streamed.Dispose();

        Assert.True(content.IsDisposed);
        Assert.True(responseContent.IsDisposed);
    }

    private sealed class TrackingMemoryStream : MemoryStream
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class TrackingByteArrayContent(byte[] content) : ByteArrayContent(content)
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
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
