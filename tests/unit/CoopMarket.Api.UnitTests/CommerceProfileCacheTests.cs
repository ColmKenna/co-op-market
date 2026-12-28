using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class CommerceProfileCacheTests
{
    private static readonly CommerceProfileDto Buyer = new([CommerceRole.Customer], CommerceRole.Customer, false, null);
    private static readonly CommerceProfileDto Seller = new([CommerceRole.Retailer], CommerceRole.Retailer, true, null);

    private static DefaultHttpContext Context(string account) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", account), new Claim("nickname", "Member")], "test"))
    };

    [Fact]
    public async Task Should_CoalesceOnlyWithinOneAccount_AndRefreshAfterFiveMinutesOrReload()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = Context("a") };
        var clock = new FakeTimeProvider();
        var cache = new CommerceProfileCache(memory, accessor, clock);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        async Task<ApiResult<CommerceProfileDto>> Fetch(CancellationToken token)
        {
            Interlocked.Increment(ref reads);
            await ready.Task.WaitAsync(token);
            return new(HttpStatusCode.OK, Buyer);
        }

        var requests = Enumerable.Range(0, 10).Select(_ => cache.GetOrFetchAsync(Fetch, default)).ToArray();
        ready.SetResult();
        await Task.WhenAll(requests);
        Assert.Equal(1, reads);
        clock.Advance(TimeSpan.FromMinutes(5));
        await cache.GetOrFetchAsync(Fetch, default);
        Assert.Equal(2, reads);
        accessor.HttpContext.Request.Headers.CacheControl = "no-cache";
        await cache.GetOrFetchAsync(Fetch, default);
        Assert.Equal(3, reads);
        accessor.HttpContext = Context("b");
        await cache.GetOrFetchAsync(Fetch, default);
        Assert.Equal(4, reads);
    }

    [Fact]
    public async Task Should_RejectStaleInFlightValues_AndAvoidCachingRefusals()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = Context("a") };
        var cache = new CommerceProfileCache(memory, accessor);
        var pending = new TaskCompletionSource<ApiResult<CommerceProfileDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = cache.GetOrFetchAsync(_ => pending.Task, default);
        cache.SetCurrent(Seller);
        pending.SetResult(new(HttpStatusCode.OK, Buyer));
        await started;
        Assert.Same(Seller, (await cache.GetOrFetchAsync(_ => throw new InvalidOperationException(), default)).Value);
        cache.InvalidateCurrent();
        var refused = await cache.GetOrFetchAsync(_ => Task.FromResult(new ApiResult<CommerceProfileDto>(HttpStatusCode.Forbidden, null)), default);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Same(Buyer, (await cache.GetOrFetchAsync(_ => pending.Task, default)).Value);
    }
}
