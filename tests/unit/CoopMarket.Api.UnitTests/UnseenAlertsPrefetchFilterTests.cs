using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Pages;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class UnseenAlertsPrefetchFilterTests
{
    private const string SuspendedJson =
        """{"current":{"reason":"Sold a borrowed drill","startedAtUtc":"2026-07-01T10:00:00+00:00","contactEmail":"support@coopmarket.test"},"paused":null}""";

    private const string CommerceProfileJson =
        """{"roles":["Wholesaler","Customer"],"defaultRole":"Wholesaler","needsBusinessProfile":false,"business":null}""";

    private const string UnseenAlertsJson = """{"count":1,"recent":[]}""";

    [Theory]
    [InlineData("POST", true, true)]
    [InlineData("GET", false, false)]
    [InlineData("GET", true, false)]
    public async Task Should_SkipAllPrefetches_When_MethodIsPostOrUserLacksDisplayName(
        string method,
        bool isAuthenticated,
        bool hasDisplayName)
    {
        var requests = new ConcurrentQueue<string>();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var handler = new AsyncStubHandler((request, _) =>
        {
            requests.Enqueue(request.RequestUri!.AbsolutePath);
            return Task.FromResult(JsonResponse("{}"));
        });

        DefaultHttpContext httpContext = CreateFilterHttpContext(
            handler,
            memoryCache,
            clock,
            method: method,
            isAuthenticated: isAuthenticated,
            nickname: hasDisplayName ? "Alice" : null);

        bool nextCalled = false;
        await RunFilterAsync(httpContext, "/Listings/Index", () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        Assert.True(nextCalled);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Should_SkipUnseenAlertsAndWaitForCommerce_When_PathIsActivity()
    {
        var requests = new ConcurrentQueue<string>();
        var commerceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCommerce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var handler = new AsyncStubHandler(async (request, cancellationToken) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            requests.Enqueue(path);
            if (path == "/api/v1/commerce/me")
            {
                commerceStarted.TrySetResult();
                await releaseCommerce.Task.WaitAsync(cancellationToken);
                return JsonResponse(CommerceProfileJson);
            }

            if (path == "/api/v1/members/me/suspension")
                return JsonResponse(SuspendedJson);

            return JsonResponse("[]");
        });

        // Prime suspended standing so we also confirm /Activity skips MemberRequests prefetch.
        var apiForPrime = new CoopMarketApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });
        await new MemberStanding(apiForPrime, memoryCache, clock).FindSuspensionAsync(CreateUserContext("alice", "Alice"));
        requests.Clear();

        DefaultHttpContext httpContext = CreateFilterHttpContext(handler, memoryCache, clock);

        bool nextFinished = false;
        Task filterTask = RunFilterAsync(httpContext, "/Activity", () =>
        {
            nextFinished = true;
            return Task.CompletedTask;
        });

        await commerceStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Filter must wait for the prefetched commerce call to finish even after next() completes.
        Assert.True(nextFinished);
        Assert.False(filterTask.IsCompleted);

        releaseCommerce.SetResult();
        await filterTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("/api/v1/commerce/me", requests);
        Assert.DoesNotContain("/api/v1/alerts/unseen", requests);
        Assert.DoesNotContain("/api/v1/requests", requests);
    }

    [Fact]
    public async Task Should_PrefetchMemberRequests_When_KnownSuspendedAndNotDeleteOrActivity()
    {
        var requests = new ConcurrentQueue<string>();
        var memberRequestsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var handler = new AsyncStubHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            requests.Enqueue(path);
            if (path == "/api/v1/requests")
                memberRequestsStarted.TrySetResult();

            return Task.FromResult(path switch
            {
                "/api/v1/members/me/suspension" => JsonResponse(SuspendedJson),
                "/api/v1/alerts/unseen" => JsonResponse(UnseenAlertsJson),
                "/api/v1/commerce/me" => JsonResponse(CommerceProfileJson),
                "/api/v1/requests" => JsonResponse("[]"),
                _ => JsonResponse("{}")
            });
        });

        // Prime standing cache as suspended.
        var apiForPrime = new CoopMarketApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });
        Assert.NotNull(await new MemberStanding(apiForPrime, memoryCache, clock).FindSuspensionAsync(CreateUserContext("alice", "Alice")));
        requests.Clear();

        DefaultHttpContext httpContext = CreateFilterHttpContext(handler, memoryCache, clock);

        await RunFilterAsync(httpContext, "/Listings/Index", async () =>
        {
            await memberRequestsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await httpContext.RequestServices.GetRequiredService<UnseenAlerts>().GetSummaryAsync(httpContext);
            await httpContext.RequestServices.GetRequiredService<ActiveCommerceSession>().WaitIfPrefetchedAsync(httpContext);
            await httpContext.RequestServices.GetRequiredService<MemberRequests>().GetAllAsync(CancellationToken.None);
        });

        Assert.Contains("/api/v1/alerts/unseen", requests);
        Assert.Contains("/api/v1/commerce/me", requests);
        Assert.Contains("/api/v1/requests", requests);
    }

    [Fact]
    public async Task Should_SkipMemberRequestsPrefetch_When_PathIsAccountDelete()
    {
        var requests = new ConcurrentQueue<string>();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var handler = new AsyncStubHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            requests.Enqueue(path);
            return Task.FromResult(path switch
            {
                "/api/v1/members/me/suspension" => JsonResponse(SuspendedJson),
                "/api/v1/alerts/unseen" => JsonResponse(UnseenAlertsJson),
                "/api/v1/commerce/me" => JsonResponse(CommerceProfileJson),
                "/api/v1/requests" => JsonResponse("[]"),
                _ => JsonResponse("{}")
            });
        });

        // Prime standing cache as suspended.
        var apiForPrime = new CoopMarketApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });
        Assert.NotNull(await new MemberStanding(apiForPrime, memoryCache, clock).FindSuspensionAsync(CreateUserContext("alice", "Alice")));
        requests.Clear();

        DefaultHttpContext httpContext = CreateFilterHttpContext(handler, memoryCache, clock);

        await RunFilterAsync(httpContext, "/Account/Delete", async () =>
        {
            await httpContext.RequestServices.GetRequiredService<UnseenAlerts>().GetSummaryAsync(httpContext);
            await httpContext.RequestServices.GetRequiredService<ActiveCommerceSession>().WaitIfPrefetchedAsync(httpContext);
        });

        Assert.Contains("/api/v1/alerts/unseen", requests);
        Assert.Contains("/api/v1/commerce/me", requests);
        Assert.DoesNotContain("/api/v1/requests", requests);
    }

    private static DefaultHttpContext CreateFilterHttpContext(
        HttpMessageHandler handler,
        IMemoryCache memoryCache,
        TimeProvider timeProvider,
        string method = "GET",
        bool isAuthenticated = true,
        string? sub = "alice",
        string? nickname = "Alice")
    {
        var accessor = new HttpContextAccessor();
        var profileCache = new OwnProfileCache(memoryCache, accessor, timeProvider);
        var client = new CoopMarketApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") },
            placesCache: null,
            ownProfileCache: profileCache);
        var roleCookie = new RoleSessionCookie(new EphemeralDataProtectionProvider());

        var services = new ServiceCollection();
        services.AddSingleton(memoryCache);
        services.AddSingleton(timeProvider);
        services.AddSingleton(profileCache);
        services.AddSingleton(client);
        services.AddSingleton(roleCookie);
        services.AddScoped<ActiveCommerceSession>();
        services.AddScoped<UnseenAlerts>();
        services.AddScoped<MemberStanding>();
        services.AddScoped<MemberRequests>();

        ServiceProvider provider = services.BuildServiceProvider();
        DefaultHttpContext context = isAuthenticated
            ? CreateUserContext(sub, nickname)
            : new DefaultHttpContext();
        context.Request.Method = method;
        context.RequestServices = provider;
        accessor.HttpContext = context;
        return context;
    }

    private static DefaultHttpContext CreateUserContext(string? sub, string? nickname)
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

    private static async Task RunFilterAsync(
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

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class AsyncStubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
