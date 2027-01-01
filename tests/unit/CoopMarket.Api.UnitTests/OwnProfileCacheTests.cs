using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Pages;
using CoopMarket.Web.Pages.Account;
using CoopMarket.Web.Pages.Commerce;
using CoopMarket.Web.Pages.Members;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;
using CoopMarket.Web.Sessions.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;
using ListingsIndexModel = CoopMarket.Web.Pages.Listings.IndexModel;
using NewReportModel = CoopMarket.Web.Pages.Reports.NewModel;
using NewRequestModel = CoopMarket.Web.Pages.Requests.NewModel;

namespace CoopMarket.Api.UnitTests;

public sealed class OwnProfileCacheTests(ITestOutputHelper output)
{
    private static readonly Guid MemberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ListingId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CaseId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ReportId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly string CorkMemberJson =
        $$"""{"id":"{{MemberId}}","displayName":"Ally","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Cork","isYou":true,"distanceKm":null}""";

    private static readonly string GalwayMemberJson =
        $$"""{"id":"{{MemberId}}","displayName":"Ally","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Galway","isYou":true,"distanceKm":null}""";

    private static readonly string CommerceProfileJson =
        """{"roles":["Wholesaler","Customer"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"name":"Cork Co-op","contactEmail":"coop@example.test","isNotVatRegistered":true,"vatNumber":null,"addressLine1":"1 Main St","addressLine2":null,"place":"Cork","postcode":null,"isComplete":true,"missingFields":[]}}""";

    private static readonly string AvailableListingJson =
        $$"""{"id":"{{ListingId}}","kind":"Item","title":"Drill","description":"Cordless","quantity":null,"useBy":null,"area":"Cork","isAvailable":true,"hasExpired":false,"publishedAtUtc":"2026-01-01T00:00:00Z","photoIds":[],"memberId":"{{Guid.NewGuid()}}","memberName":"Bri","isYours":false,"distanceKm":null}""";

    private static readonly string NearbyCorkJson =
        """{"place":"Cork","radiusKm":25,"listings":[],"hasMore":false}""";

    private static readonly string NearbyGalwayJson =
        """{"place":"Galway","radiusKm":25,"listings":[],"hasMore":false}""";

    private static readonly string EmailPreferencesJson =
        """{"requestsAndMessages":true,"loansAndReturns":false,"reviewsAndVouches":true,"reportsAndClaims":false,"business":true}""";

    private static readonly string WholesalerAffiliationsJson =
        """{"pending":[],"active":[]}""";

    private static readonly string SalespersonAffiliationsJson =
        """{"pending":[],"active":[]}""";

    private static readonly string WholesalerSearchJson =
        """{"items":[],"hasMore":false}""";

    private static readonly string OwnVerificationJson =
        """{"summary":null,"area":"Cork","latest":null}""";

    private static readonly string SeenAlertsJson =
        """{"urgent":[],"alerts":[],"hasMore":false}""";

    private static readonly string AccountJson =
        """{"roles":[]}""";

    [Fact]
    public async Task Should_CacheOwnProfileWithinTtl_When_EnsureOwnProfileIsCalledRepeatedly()
    {
        int requestCount = 0;
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = CreateHttpContext(sub: "alice", nickname: "Ally") };
        var profileCache = new OwnProfileCache(memoryCache, accessor, clock);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/api/v1/members/me", request.RequestUri?.AbsolutePath);
            Interlocked.Increment(ref requestCount);
            return JsonResponse(CorkMemberJson);
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        Assert.False(profileCache.HasCachedProfile(accessor.HttpContext.User));

        ApiResult<MemberDto> first = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.True(profileCache.HasCachedProfile(accessor.HttpContext.User));

        ApiResult<MemberDto> second = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);

        Assert.Equal(1, requestCount);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(first.Value, second.Value);

        clock.Advance(OwnProfileCache.CacheDuration + TimeSpan.FromSeconds(1));
        Assert.False(profileCache.HasCachedProfile(accessor.HttpContext.User));

        ApiResult<MemberDto> afterExpiry = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);

        Assert.Equal(2, requestCount);
        Assert.Equal(HttpStatusCode.OK, afterExpiry.Status);
        Assert.Equal("Cork", afterExpiry.Value?.Area);
    }

    [Fact]
    public async Task Should_CoalesceConcurrentRequestsForSameSubject_When_CacheIsCold()
    {
        int requestCount = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = CreateHttpContext(sub: "alice", nickname: "Ally") };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new AsyncStubHandler(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref requestCount);
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return JsonResponse(CorkMemberJson);
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        Task<ApiResult<MemberDto>>[] calls =
            [.. Enumerable.Range(0, 10).Select(_ => client.EnsureOwnProfileAsync("Ally", CancellationToken.None))];

        await started.Task;
        release.SetResult();
        ApiResult<MemberDto>[] results = await Task.WhenAll(calls);

        Assert.Equal(1, requestCount);
        Assert.All(results, result =>
        {
            Assert.Equal(HttpStatusCode.OK, result.Status);
            Assert.Equal("Cork", result.Value?.Area);
        });
    }

    [Fact]
    public async Task Should_NotBlockOtherAccounts_When_OneAccountLookupIsInFlight()
    {
        var aliceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAlice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor();
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new AsyncStubHandler(async (request, cancellationToken) =>
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (body.Contains("Ally", StringComparison.Ordinal))
            {
                aliceStarted.TrySetResult();
                await releaseAlice.Task.WaitAsync(cancellationToken);
                return JsonResponse(CorkMemberJson);
            }

            return JsonResponse(GalwayMemberJson);
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        Task<ApiResult<MemberDto>> aliceTask = Task.Run(async () =>
        {
            accessor.HttpContext = CreateHttpContext(sub: "alice", nickname: "Ally");
            return await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        });
        await aliceStarted.Task;

        Task<ApiResult<MemberDto>> bobTask = Task.Run(async () =>
        {
            accessor.HttpContext = CreateHttpContext(sub: "bob", nickname: "Bob");
            return await client.EnsureOwnProfileAsync("Bob", CancellationToken.None);
        });

        ApiResult<MemberDto> bobResult = await bobTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.OK, bobResult.Status);
        Assert.Equal("Galway", bobResult.Value?.Area);
        Assert.False(aliceTask.IsCompleted);

        releaseAlice.SetResult();
        ApiResult<MemberDto> aliceResult = await aliceTask;
        Assert.Equal("Cork", aliceResult.Value?.Area);
    }

    [Fact]
    public async Task Should_ReleaseLockCleanlyForWaitingCaller_When_FirstCallerCancels()
    {
        int requestCount = 0;
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = CreateHttpContext(sub: "alice", nickname: "Ally") };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new AsyncStubHandler(async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref requestCount) == 1)
            {
                firstStarted.TrySetResult();
                await firstBlocked.Task.WaitAsync(cancellationToken);
            }

            return JsonResponse(CorkMemberJson);
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        using var firstCts = new CancellationTokenSource();
        Task<ApiResult<MemberDto>> firstCall = client.EnsureOwnProfileAsync("Ally", firstCts.Token);
        await firstStarted.Task;

        Task<ApiResult<MemberDto>> secondCall = client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        firstCts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstCall);
        ApiResult<MemberDto> secondResult = await secondCall;

        Assert.Equal(2, requestCount);
        Assert.Equal(HttpStatusCode.OK, secondResult.Status);
        Assert.Equal("Cork", secondResult.Value?.Area);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    [InlineData("null")]
    public async Task Should_NotCacheFailedResponses_When_EnsureOwnProfileFails(string failure)
    {
        int requestCount = 0;
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = CreateHttpContext(sub: "alice", nickname: "Ally") };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, _ =>
        {
            if (Interlocked.Increment(ref requestCount) == 1)
                return failure switch
                {
                    "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    "unreachable" => throw new HttpRequestException(),
                    "timeout" => throw new TaskCanceledException(),
                    _ => JsonResponse("null")
                };

            return JsonResponse(CorkMemberJson);
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        ApiResult<MemberDto> failed = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.Null(failed.Value);
        Assert.False(profileCache.HasCachedProfile(accessor.HttpContext.User));

        ApiResult<MemberDto> recovered = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        ApiResult<MemberDto> cached = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);

        Assert.Equal(2, requestCount);
        Assert.Equal(HttpStatusCode.OK, recovered.Status);
        Assert.Equal("Cork", recovered.Value?.Area);
        Assert.Equal(HttpStatusCode.OK, cached.Status);
        Assert.Equal("Cork", cached.Value?.Area);
        Assert.True(profileCache.HasCachedProfile(accessor.HttpContext.User));
    }

    [Theory]
    [InlineData(null, "Ally")]
    [InlineData("", "Ally")]
    [InlineData("alice", null)]
    [InlineData("alice", "")]
    public async Task Should_NotCache_When_SubOrNicknameClaimIsMissing(string? sub, string? nickname)
    {
        int requestCount = 0;
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = CreateHttpContext(sub: sub, nickname: nickname) };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, _ =>
        {
            Interlocked.Increment(ref requestCount);
            return JsonResponse(CorkMemberJson);
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);

        Assert.Equal(2, requestCount);
        Assert.False(profileCache.HasCachedProfile(accessor.HttpContext.User));
    }

    [Theory]
    [InlineData("Cache-Control", "no-cache")]
    [InlineData("Cache-Control", "max-age=0")]
    [InlineData("Pragma", "no-cache")]
    public async Task Should_BypassCacheRead_When_RequestAsksForFreshResponse(string headerName, string headerValue)
    {
        int requestCount = 0;
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = CreateHttpContext(sub: "alice", nickname: "Ally") };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, _ =>
            Interlocked.Increment(ref requestCount) == 1
                ? JsonResponse(CorkMemberJson)
                : JsonResponse(GalwayMemberJson));
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        ApiResult<MemberDto> first = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.Equal("Cork", first.Value?.Area);

        DefaultHttpContext reloadContext = CreateHttpContext(sub: "alice", nickname: "Ally");
        reloadContext.Request.Headers[headerName] = headerValue;
        accessor.HttpContext = reloadContext;

        ApiResult<MemberDto> refreshed = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.Equal(2, requestCount);
        Assert.Equal("Galway", refreshed.Value?.Area);
    }

    [Fact]
    public async Task Should_UpdateCachedAreaImmediatelyForIndexAndListings_When_SetAreaAsyncSucceeds()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        DefaultHttpContext httpContext = CreateHttpContext(sub: "alice", nickname: "Ally");
        var accessor = new HttpContextAccessor { HttpContext = httpContext };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/v1/members/me") => JsonResponse(CorkMemberJson),
            ("PUT", "/api/v1/members/me/area") => JsonResponse(GalwayMemberJson),
            ("GET", "/api/v1/commerce/me") => JsonResponse(CommerceProfileJson),
            ("GET", "/api/v1/listings/nearby") => JsonResponse(
                request.RequestUri.Query.Contains("Galway", StringComparison.Ordinal) ? NearbyGalwayJson : NearbyCorkJson),
            ("GET", "/api/v1/places") => JsonResponse("""["Cork","Galway"]"""),
            _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}")
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        // Warm the cache with Cork.
        ApiResult<MemberDto> initial = await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.Equal("Cork", initial.Value?.Area);
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));

        // Update area to Galway via SetAreaAsync -> writes through to cache.
        ApiResult<MemberDto> updated = await client.SetAreaAsync("Galway", CancellationToken.None);
        Assert.Equal("Galway", updated.Value?.Area);

        // Visiting /Index sees Galway immediately without another PUT /api/v1/members/me.
        var indexModel = AttachContext(
            new IndexModel(client, CreateCommerceSession(client), EmptyConfig()),
            CreateHttpContext(sub: "alice", nickname: "Ally"));
        accessor.HttpContext = indexModel.HttpContext;
        await indexModel.OnGetAsync(CancellationToken.None);

        Assert.Equal("Galway", indexModel.Member?.Area);
        Assert.False(indexModel.ApiFailed);
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));

        // Visiting /Listings/Index sees Galway immediately without another PUT /api/v1/members/me.
        var listingsModel = AttachContext(
            new ListingsIndexModel(client),
            CreateHttpContext(sub: "alice", nickname: "Ally"));
        accessor.HttpContext = listingsModel.HttpContext;
        await listingsModel.OnGetAsync(CancellationToken.None);

        Assert.Equal("Galway", listingsModel.Place);
        Assert.Equal("Galway", listingsModel.Found?.Place);
        Assert.False(listingsModel.ApiFailed);
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));
    }

    [Fact]
    public async Task Should_EvictCachedProfile_When_DeleteAccountAsyncOrEndedSessionsRuns()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        DefaultHttpContext httpContext = CreateHttpContext(sub: "alice", nickname: "Ally");
        var accessor = new HttpContextAccessor { HttpContext = httpContext };
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/v1/members/me") => JsonResponse(CorkMemberJson),
            ("DELETE", "/api/v1/members/me") => new HttpResponseMessage(HttpStatusCode.NoContent),
            _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}")
        });
        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.True(profileCache.HasCachedProfile(httpContext.User));
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));

        // DeleteAccountAsync evicts the cache entry.
        ApiResult<Done> deleted = await client.DeleteAccountAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
        Assert.False(profileCache.HasCachedProfile(httpContext.User));

        // Subsequent EnsureOwnProfileAsync must hit the API again.
        await client.EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.Equal(2, handler.CountFor("PUT", "/api/v1/members/me"));
        Assert.True(profileCache.HasCachedProfile(httpContext.User));

        // EndedSessions.EndAsync evicts the cached entry for the user.
        DbContextOptions<SessionsDbContext> dbOptions = new DbContextOptionsBuilder<SessionsDbContext>().Options;
        using var db = new SessionsDbContext(dbOptions);
        var endedSessions = new EndedSessions(db, memoryCache, TimeProvider.System, profileCache);
        await endedSessions.EndAsync(httpContext.User, CancellationToken.None);

        Assert.False(profileCache.HasCachedProfile(httpContext.User));
    }

    [Theory]
    [InlineData("/Index")]
    [InlineData("/Commerce/Roles")]
    public async Task Should_SkipCommercePrefetchOnColdCacheAndRetryCleanlyAfterFailure(string viewEnginePath)
    {
        int profileAttempts = 0;
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor();
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(30), request =>
            (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("PUT", "/api/v1/members/me") => Interlocked.Increment(ref profileAttempts) == 1
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : JsonResponse(CorkMemberJson),
                ("GET", "/api/v1/commerce/me") => JsonResponse(CommerceProfileJson),
                ("GET", "/api/v1/alerts/unseen") => JsonResponse("""{"count":0,"recent":[]}"""),
                _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}")
            });

        // First cold visit fails on PUT /api/v1/members/me: commerce prefetch must be skipped.
        DefaultHttpContext firstContext = CreateFilterHttpContext(handler, memoryCache, profileCache, accessor);
        await RunThroughPrefetchFilterAsync(firstContext, viewEnginePath, async () =>
        {
            CoopMarketApiClient client = firstContext.RequestServices.GetRequiredService<CoopMarketApiClient>();
            ActiveCommerceSession commerce = firstContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
            if (viewEnginePath == "/Index")
            {
                var page = AttachContext(new IndexModel(client, commerce, EmptyConfig()), firstContext);
                await page.OnGetAsync(CancellationToken.None);
                Assert.True(page.ApiFailed);
                Assert.Null(page.Member);
                Assert.Null(page.Commerce);
            }
            else
            {
                var page = AttachContext(new RolesModel(client, commerce), firstContext);
                await page.OnGetAsync(CancellationToken.None);
                Assert.True(page.ApiFailed);
                Assert.Empty(page.ExistingRoles);
            }
        });

        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));
        Assert.Equal(0, handler.CountFor("GET", "/api/v1/commerce/me"));
        Assert.False(profileCache.HasCachedProfile(firstContext.User));

        // Second cold visit (after API recovers) still skips prefetch, calls PUT /api/v1/members/me first, then commerce.
        DefaultHttpContext secondContext = CreateFilterHttpContext(handler, memoryCache, profileCache, accessor);
        await RunThroughPrefetchFilterAsync(secondContext, viewEnginePath, async () =>
        {
            CoopMarketApiClient client = secondContext.RequestServices.GetRequiredService<CoopMarketApiClient>();
            ActiveCommerceSession commerce = secondContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
            if (viewEnginePath == "/Index")
            {
                var page = AttachContext(new IndexModel(client, commerce, EmptyConfig()), secondContext);
                await page.OnGetAsync(CancellationToken.None);
                Assert.False(page.ApiFailed);
                Assert.NotNull(page.Member);
                Assert.NotNull(page.Commerce);
                Assert.Equal(CommerceRole.Wholesaler, page.ActiveRole);
            }
            else
            {
                var page = AttachContext(new RolesModel(client, commerce), secondContext);
                await page.OnGetAsync(CancellationToken.None);
                Assert.False(page.ApiFailed);
                Assert.Equal([CommerceRole.Wholesaler, CommerceRole.Customer], page.ExistingRoles);
                Assert.Equal(CommerceRole.Wholesaler, page.ActiveRole);
            }
        });

        Assert.Equal(2, handler.CountFor("PUT", "/api/v1/members/me"));
        Assert.Equal(1, handler.CountFor("GET", "/api/v1/commerce/me"));
        Assert.True(handler.CompletedBefore("/api/v1/members/me", "/api/v1/commerce/me"));
        Assert.True(profileCache.HasCachedProfile(secondContext.User));
    }

    [Theory]
    [InlineData("/Index")]
    [InlineData("/Commerce/Roles")]
    public async Task Should_StartCommercePrefetchInParallel_When_OwnProfileCacheIsWarm(string viewEnginePath)
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor();
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(
            TimeSpan.Zero,
            request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("PUT", "/api/v1/members/me") => JsonResponse(CorkMemberJson),
                ("GET", "/api/v1/commerce/me") => JsonResponse(CommerceProfileJson),
                ("GET", "/api/v1/alerts/unseen") => JsonResponse("""{"count":1,"recent":[]}"""),
                _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}")
            },
            overlapBarrier: ("/api/v1/alerts/unseen", "/api/v1/commerce/me"));

        // Warm the profile cache.
        DefaultHttpContext warmSetup = CreateFilterHttpContext(handler, memoryCache, profileCache, accessor);
        await warmSetup.RequestServices.GetRequiredService<CoopMarketApiClient>()
            .EnsureOwnProfileAsync("Ally", CancellationToken.None);
        Assert.True(profileCache.HasCachedProfile(warmSetup.User));

        bool commerceAlreadyStartedBeforeHandler = false;
        UnseenSummary? unseenSummary = null;
        DefaultHttpContext warmContext = CreateFilterHttpContext(handler, memoryCache, profileCache, accessor);
        await RunThroughPrefetchFilterAsync(warmContext, viewEnginePath, async () =>
        {
            // The filter must have already started GET /api/v1/commerce/me before the page handler body executes.
            commerceAlreadyStartedBeforeHandler = handler.CountFor("GET", "/api/v1/commerce/me") == 1;
            CoopMarketApiClient client = warmContext.RequestServices.GetRequiredService<CoopMarketApiClient>();
            ActiveCommerceSession commerce = warmContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
            UnseenAlerts unseen = warmContext.RequestServices.GetRequiredService<UnseenAlerts>();
            if (viewEnginePath == "/Index")
            {
                var page = AttachContext(new IndexModel(client, commerce, EmptyConfig()), warmContext);
                await page.OnGetAsync(CancellationToken.None);
                Assert.False(page.ApiFailed);
                Assert.Equal("Cork", page.Member?.Area);
                Assert.Equal(CommerceRole.Wholesaler, page.ActiveRole);
            }
            else
            {
                var page = AttachContext(new RolesModel(client, commerce), warmContext);
                await page.OnGetAsync(CancellationToken.None);
                Assert.False(page.ApiFailed);
                Assert.Equal([CommerceRole.Wholesaler, CommerceRole.Customer], page.ExistingRoles);
                Assert.Equal(CommerceRole.Wholesaler, page.ActiveRole);
            }

            // Await the prefetched unseen alerts summary just as _Layout does during rendering.
            unseenSummary = await unseen.GetSummaryAsync(warmContext);
        });

        Assert.True(commerceAlreadyStartedBeforeHandler, $"Expected filter to prefetch GET /api/v1/commerce/me on warm {viewEnginePath}.");
        Assert.Equal(1, unseenSummary?.Count);
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));
        Assert.Equal(1, handler.CountFor("GET", "/api/v1/commerce/me"));
        Assert.Equal(1, handler.CountFor("GET", "/api/v1/alerts/unseen"));
        Assert.True(
            handler.Overlapped("/api/v1/alerts/unseen", "/api/v1/commerce/me"),
            $"Expected GET /api/v1/commerce/me to overlap with GET /api/v1/alerts/unseen on warm {viewEnginePath}.");
    }

    [Fact]
    public async Task Should_EliminateRepeatEnsureOwnProfileCallsAcrossAllTwelveAffectedRazorPages()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor();
        var profileCache = new OwnProfileCache(memoryCache, accessor);
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request =>
            (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("PUT", "/api/v1/members/me") => JsonResponse(CorkMemberJson),
                ("GET", "/api/v1/commerce/me") => JsonResponse(CommerceProfileJson),
                ("GET", "/api/v1/alerts") => JsonResponse(SeenAlertsJson),
                ("GET", "/api/v1/requests") => JsonResponse("[]"),
                ("GET", "/api/v1/listings/interests") => JsonResponse("[]"),
                ("GET", "/api/v1/me") => JsonResponse(AccountJson),
                ("GET", "/api/v1/listings/nearby") => JsonResponse(NearbyCorkJson),
                ("GET", "/api/v1/places") => JsonResponse("""["Cork","Galway"]"""),
                ("GET", var p) when p == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
                ("GET", "/api/v1/loans") => JsonResponse("[]"),
                ("GET", "/api/v1/members/me/verifications") => JsonResponse(OwnVerificationJson),
                ("PUT", var p) when p == $"/api/v1/reports/{ReportId}" => JsonResponse($$"""{"caseId":"{{CaseId}}"}"""),
                ("POST", "/api/v1/members/me/export") => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent("PK"u8.ToArray())
                },
                ("GET", "/api/v1/alerts/email-preferences") => JsonResponse(EmailPreferencesJson),
                ("GET", "/api/v1/commerce/me/business/changes") => JsonResponse("[]"),
                ("GET", "/api/v1/commerce/me/affiliations") => JsonResponse(WholesalerAffiliationsJson),
                ("GET", "/api/v1/commerce/wholesalers") => JsonResponse(WholesalerSearchJson),
                ("GET", "/api/v1/commerce/me/wholesalers") => JsonResponse(SalespersonAffiliationsJson),
                ("GET", "/api/v1/commerce/me/territories") => JsonResponse("""{"items":[]}"""),
                _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}")
            });

        CoopMarketApiClient client = CreateApiClient(handler, ownProfileCache: profileCache);

        // 1. /Index (cold then warm)
        IndexModel indexCold = await RunIndexAsync(client, accessor);
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));
        IndexModel indexWarm = await RunIndexAsync(client, accessor);
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));
        Assert.Equal(indexCold.Member, indexWarm.Member);
        Assert.Equal(indexCold.Commerce?.Roles, indexWarm.Commerce?.Roles);
        Assert.Equal(indexCold.Commerce?.DefaultRole, indexWarm.Commerce?.DefaultRole);
        Assert.Equal(indexCold.Commerce?.Business?.Name, indexWarm.Commerce?.Business?.Name);
        Assert.Equal(indexCold.ActiveRole, indexWarm.ActiveRole);
        Assert.Equal(indexCold.ApiFailed, indexWarm.ApiFailed);

        // 2. /Activity
        var activity = AttachContext(new ActivityModel(client, new UnseenAlerts(client, memoryCache, TimeProvider.System), new MemberRequests(client)), NextContext(accessor));
        Assert.IsType<PageResult>(await activity.OnGetAsync(CancellationToken.None));
        Assert.False(activity.ApiFailed);

        // 3. /Listings/Index
        var listings = AttachContext(new ListingsIndexModel(client), NextContext(accessor));
        Assert.IsType<PageResult>(await listings.OnGetAsync(CancellationToken.None));
        Assert.Equal("Cork", listings.Place);
        Assert.False(listings.ApiFailed);

        // 4. /Requests/New
        var newRequest = AttachContext(new NewRequestModel(client), NextContext(accessor));
        newRequest.ListingId = ListingId;
        Assert.IsType<PageResult>(await newRequest.OnGetAsync(CancellationToken.None));
        Assert.False(newRequest.ApiFailed);
        Assert.NotNull(newRequest.Listing);

        // 5. /Members/Verify
        var verify = AttachContext(new VerifyModel(client), NextContext(accessor));
        Assert.IsType<PageResult>(await verify.OnGetAsync(CancellationToken.None));
        Assert.False(verify.ApiFailed);
        Assert.Equal("Cork", verify.Current?.Area);

        // 6. /Reports/New
        var report = AttachContext(new NewReportModel(client), NextContext(accessor));
        report.Id = ReportId;
        report.Type = ReportSubject.Listing;
        report.About = ListingId;
        report.Reason = ReportReason.Other;
        report.Details = "Test";
        var reportRedirect = Assert.IsType<RedirectToPageResult>(await report.OnPostAsync(CancellationToken.None));
        Assert.Equal("/Reports/Details", reportRedirect.PageName);
        Assert.False(report.ApiFailed);

        // 7. /Account/Download
        var download = AttachContext(new DownloadModel(client, TimeProvider.System), NextContext(accessor));
        var fileResult = Assert.IsType<FileStreamResult>(await download.OnPostAsync(CancellationToken.None));
        Assert.Equal("application/zip", fileResult.ContentType);
        Assert.False(download.ApiFailed);

        // 8. /Account/Notifications
        var notifications = AttachContext(new NotificationsModel(client), NextContext(accessor));
        Assert.IsType<PageResult>(await notifications.OnGetAsync(CancellationToken.None));
        Assert.False(notifications.ApiFailed);
        Assert.True(notifications.RequestsAndMessages);
        Assert.False(notifications.LoansAndReturns);

        // 9. /Commerce/Roles
        var roles = AttachContext(new RolesModel(client, CreateCommerceSession(client)), NextContext(accessor));
        Assert.IsType<PageResult>(await roles.OnGetAsync(CancellationToken.None));
        Assert.False(roles.ApiFailed);
        Assert.Equal([CommerceRole.Wholesaler, CommerceRole.Customer], roles.ExistingRoles);
        Assert.Equal(CommerceRole.Wholesaler, roles.ActiveRole);

        // 10. /Commerce/Business
        var business = AttachContext(new BusinessModel(client, CreateCommerceSession(client)), NextContext(accessor));
        Assert.IsType<PageResult>(await business.OnGetAsync(CancellationToken.None));
        Assert.False(business.ApiFailed);
        Assert.Equal("Cork Co-op", business.Name);
        Assert.True(business.IsComplete);

        // 11. /Commerce/Affiliations
        var affiliations = AttachContext(new AffiliationsModel(client), NextContext(accessor));
        Assert.IsType<PageResult>(await affiliations.OnGetAsync(CancellationToken.None));
        Assert.False(affiliations.ApiFailed);
        Assert.NotNull(affiliations.Affiliations);

        // 12. /Commerce/Wholesalers
        var wholesalers = AttachContext(new WholesalersModel(client), NextContext(accessor));
        Assert.IsType<PageResult>(await wholesalers.OnGetAsync(CancellationToken.None));
        Assert.False(wholesalers.ApiFailed);
        Assert.NotNull(wholesalers.SearchResults);
        Assert.NotNull(wholesalers.Affiliations);

        // Across all 12 pages (13 page executions total), only the single initial cold call hit PUT /api/v1/members/me.
        Assert.Equal(1, handler.CountFor("PUT", "/api/v1/members/me"));
    }

    [Theory]
    [InlineData("/Index")]
    [InlineData("/Activity")]
    [InlineData("/Listings/Index")]
    [InlineData("/Account/Notifications")]
    [InlineData("/Commerce/Roles")]
    public async Task Should_DropOneFullApiRoundTripAndOverlapCommercePrefetch_When_WarmVsCold(string route)
    {
        TimeSpan simulatedRtt = TimeSpan.FromMilliseconds(60);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor();
        var profileCache = new OwnProfileCache(memoryCache, accessor, clock);

        using var coldHandler = CreateBenchmarkHandler(simulatedRtt);
        DefaultHttpContext coldContext = CreateFilterHttpContext(coldHandler, memoryCache, profileCache, accessor, clock);
        var coldSw = Stopwatch.StartNew();
        await ExecuteRouteThroughFilterAsync(coldContext, route);
        coldSw.Stop();

        // Advance past UnseenAlerts TTL (20s) while OwnProfileCache (15m) remains warm, so both
        // unseen alerts and commerce prefetch run concurrently on /Index and /Commerce/Roles.
        clock.Advance(UnseenAlerts.CacheDuration + TimeSpan.FromSeconds(1));

        (string First, string Second)? warmOverlapBarrier = route is "/Index" or "/Commerce/Roles"
            ? ("/api/v1/alerts/unseen", "/api/v1/commerce/me")
            : null;
        using var warmHandler = CreateBenchmarkHandler(simulatedRtt, warmOverlapBarrier);
        DefaultHttpContext warmContext = CreateFilterHttpContext(warmHandler, memoryCache, profileCache, accessor, clock);
        var warmSw = Stopwatch.StartNew();
        await ExecuteRouteThroughFilterAsync(warmContext, route);
        warmSw.Stop();

        int coldProfileCalls = coldHandler.CountFor("PUT", "/api/v1/members/me");
        int warmProfileCalls = warmHandler.CountFor("PUT", "/api/v1/members/me");
        output.WriteLine(
            $"{route}: cold={coldSw.ElapsedMilliseconds}ms ({coldHandler.Paths.Count} calls, {coldProfileCalls} PUT /members/me) -> " +
            $"warm={warmSw.ElapsedMilliseconds}ms ({warmHandler.Paths.Count} calls, {warmProfileCalls} PUT /members/me), " +
            $"saved={coldSw.ElapsedMilliseconds - warmSw.ElapsedMilliseconds}ms");

        string dependentPath = route switch
        {
            "/Index" => "/api/v1/commerce/me",
            "/Commerce/Roles" => "/api/v1/commerce/me",
            "/Activity" => "/api/v1/alerts",
            "/Listings/Index" => "/api/v1/listings/nearby",
            "/Account/Notifications" => "/api/v1/alerts/email-preferences",
            _ => throw new InvalidOperationException($"Unsupported route: {route}")
        };

        // Cold must complete PUT /api/v1/members/me strictly before the route's dependent API call;
        // warm eliminates that serial round-trip entirely while still issuing the dependent call.
        Assert.Equal(1, coldProfileCalls);
        Assert.Equal(0, warmProfileCalls);
        Assert.Equal(coldHandler.Paths.Count - 1, warmHandler.Paths.Count);
        Assert.True(
            coldHandler.CompletedBefore("/api/v1/members/me", dependentPath),
            $"Expected cold {route} to wait for PUT /api/v1/members/me before {dependentPath}.");
        Assert.Equal(1, warmHandler.CountFor("GET", dependentPath));

        if (route is "/Index" or "/Commerce/Roles")
        {
            Assert.True(
                warmHandler.Overlapped("/api/v1/alerts/unseen", "/api/v1/commerce/me"),
                $"Expected warm {route} to overlap prefetched GET /api/v1/commerce/me with GET /api/v1/alerts/unseen.");
        }
    }

    private static DelayedStubHandler CreateBenchmarkHandler(
        TimeSpan delay,
        (string First, string Second)? overlapBarrier = null) =>
        new(delay, request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/v1/members/me") => JsonResponse(CorkMemberJson),
            ("GET", "/api/v1/commerce/me") => JsonResponse(CommerceProfileJson),
            ("GET", "/api/v1/alerts/unseen") => JsonResponse("""{"count":0,"recent":[]}"""),
            ("GET", "/api/v1/alerts") => JsonResponse(SeenAlertsJson),
            ("GET", "/api/v1/listings/interests") => JsonResponse("[]"),
            ("GET", "/api/v1/requests") => JsonResponse("[]"),
            ("GET", "/api/v1/me") => JsonResponse(AccountJson),
            ("GET", "/api/v1/listings/nearby") => JsonResponse(NearbyCorkJson),
            ("GET", "/api/v1/places") => JsonResponse("""["Cork","Galway"]"""),
            ("GET", "/api/v1/alerts/email-preferences") => JsonResponse(EmailPreferencesJson),
            _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}")
        }, overlapBarrier);

    private static Task ExecuteRouteThroughFilterAsync(DefaultHttpContext httpContext, string route) =>
        RunThroughPrefetchFilterAsync(httpContext, route, async () =>
        {
            CoopMarketApiClient client = httpContext.RequestServices.GetRequiredService<CoopMarketApiClient>();
            ActiveCommerceSession commerce = httpContext.RequestServices.GetRequiredService<ActiveCommerceSession>();
            UnseenAlerts unseen = httpContext.RequestServices.GetRequiredService<UnseenAlerts>();

            switch (route)
            {
                case "/Index":
                {
                    var page = AttachContext(new IndexModel(client, commerce, EmptyConfig()), httpContext);
                    await page.OnGetAsync(CancellationToken.None);
                    await unseen.GetSummaryAsync(httpContext);
                    Assert.False(page.ApiFailed);
                    break;
                }
                case "/Activity":
                {
                    var page = AttachContext(new ActivityModel(client, unseen, new MemberRequests(client)), httpContext);
                    await page.OnGetAsync(CancellationToken.None);
                    Assert.False(page.ApiFailed);
                    break;
                }
                case "/Listings/Index":
                {
                    var page = AttachContext(new ListingsIndexModel(client), httpContext);
                    await page.OnGetAsync(CancellationToken.None);
                    await unseen.GetSummaryAsync(httpContext);
                    Assert.False(page.ApiFailed);
                    break;
                }
                case "/Account/Notifications":
                {
                    var page = AttachContext(new NotificationsModel(client), httpContext);
                    await page.OnGetAsync(CancellationToken.None);
                    await unseen.GetSummaryAsync(httpContext);
                    Assert.False(page.ApiFailed);
                    break;
                }
                case "/Commerce/Roles":
                {
                    var page = AttachContext(new RolesModel(client, commerce), httpContext);
                    await page.OnGetAsync(CancellationToken.None);
                    await unseen.GetSummaryAsync(httpContext);
                    Assert.False(page.ApiFailed);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unsupported route: {route}");
            }
        });

    private static async Task<IndexModel> RunIndexAsync(CoopMarketApiClient client, HttpContextAccessor accessor)
    {
        var model = AttachContext(new IndexModel(client, CreateCommerceSession(client), EmptyConfig()), NextContext(accessor));
        await model.OnGetAsync(CancellationToken.None);
        return model;
    }

    private static DefaultHttpContext NextContext(HttpContextAccessor accessor)
    {
        DefaultHttpContext context = CreateHttpContext(sub: "alice", nickname: "Ally");
        accessor.HttpContext = context;
        return context;
    }

    private static DefaultHttpContext CreateFilterHttpContext(
        HttpMessageHandler handler,
        IMemoryCache memoryCache,
        OwnProfileCache profileCache,
        HttpContextAccessor accessor,
        TimeProvider? timeProvider = null)
    {
        var services = new ServiceCollection();
        var client = CreateApiClient(handler, ownProfileCache: profileCache);
        var roleCookie = new RoleSessionCookie(new EphemeralDataProtectionProvider());
        services.AddSingleton(memoryCache);
        services.AddSingleton(timeProvider ?? TimeProvider.System);
        services.AddSingleton(profileCache);
        services.AddSingleton(client);
        services.AddSingleton(roleCookie);
        services.AddScoped<ActiveCommerceSession>();
        services.AddScoped<UnseenAlerts>();
        services.AddScoped<MemberStanding>();
        services.AddScoped<MemberRequests>();

        ServiceProvider provider = services.BuildServiceProvider();
        DefaultHttpContext context = CreateHttpContext(sub: "alice", nickname: "Ally");
        context.Request.Method = HttpMethods.Get;
        context.RequestServices = provider;
        accessor.HttpContext = context;
        return context;
    }

    private static async Task RunThroughPrefetchFilterAsync(
        DefaultHttpContext httpContext,
        string viewEnginePath,
        Func<Task> executeHandler)
    {
        var descriptor = new CompiledPageActionDescriptor { ViewEnginePath = viewEnginePath };
        var actionContext = new ActionContext(httpContext, new RouteData(), descriptor, new ModelStateDictionary());
        var pageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), actionContext.ModelState)
        };
        var executing = new PageHandlerExecutingContext(
            pageContext,
            filters: [],
            handlerMethod: null,
            handlerArguments: new Dictionary<string, object?>(),
            handlerInstance: new object());

        var filter = new UnseenAlertsPrefetchFilter();
        await filter.OnPageHandlerExecutionAsync(executing, async () =>
        {
            await executeHandler();
            return new PageHandlerExecutedContext(pageContext, filters: [], handlerMethod: null, handlerInstance: new object());
        });
    }

    private static CoopMarketApiClient CreateApiClient(
        HttpMessageHandler handler,
        PlacesCache? placesCache = null,
        OwnProfileCache? ownProfileCache = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") }, placesCache, ownProfileCache);

    private static ActiveCommerceSession CreateCommerceSession(CoopMarketApiClient client) =>
        new(client, new RoleSessionCookie(new EphemeralDataProtectionProvider()));

    private static IConfiguration EmptyConfig() => new ConfigurationBuilder().Build();

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static DefaultHttpContext CreateHttpContext(string? sub, string? nickname)
    {
        var claims = new List<Claim>();
        if (sub is not null)
            claims.Add(new Claim("sub", sub));
        if (nickname is not null)
            claims.Add(new Claim("nickname", nickname));

        return new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
        };
    }

    private static TModel AttachContext<TModel>(TModel model, DefaultHttpContext httpContext) where TModel : PageModel
    {
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), new ModelStateDictionary());
        model.PageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), actionContext.ModelState)
        };
        return model;
    }

    private sealed class AsyncStubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class DelayedStubHandler(
        TimeSpan delay,
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        (string First, string Second)? overlapBarrier = null) : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(string Method, string Path)> _requests = new();
        private readonly ConcurrentDictionary<string, (long Start, long End)> _timings = new();
        private readonly TaskCompletionSource _firstArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _secondArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyCollection<(string Method, string Path)> Paths => _requests.ToArray();

        public int CountFor(string method, string path) =>
            _requests.Count(r => string.Equals(r.Method, method, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(r.Path, path, StringComparison.Ordinal));

        public bool CompletedBefore(string firstPath, string secondPath) =>
            _timings.TryGetValue(firstPath, out (long Start, long End) first) &&
            _timings.TryGetValue(secondPath, out (long Start, long End) second) &&
            first.End <= second.Start;

        public bool Overlapped(string firstPath, string secondPath) =>
            _timings.TryGetValue(firstPath, out (long Start, long End) first) &&
            _timings.TryGetValue(secondPath, out (long Start, long End) second) &&
            first.Start < second.End && second.Start < first.End;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            _requests.Enqueue((request.Method.Method, path));
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (overlapBarrier is { } barrier)
                {
                    if (string.Equals(path, barrier.First, StringComparison.Ordinal))
                    {
                        _firstArrived.TrySetResult();
                        await _secondArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                    }
                    else if (string.Equals(path, barrier.Second, StringComparison.Ordinal))
                    {
                        _secondArrived.TrySetResult();
                        await _firstArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                    }
                }

                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken);
                return respond(request);
            }
            finally
            {
                long end = Stopwatch.GetTimestamp();
                _timings[path] = (start, end);
            }
        }
    }
}
