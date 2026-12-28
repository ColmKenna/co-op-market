using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>Shares the header count for a minute within one account and role. A cart read supplies its own count.</summary>
public sealed class CartCount(IMemoryCache memory, IHttpContextAccessor accessor, RoleSessionCookie cookie, TimeProvider clock)
{
    private readonly GenerationGuardedMemberCache<CartCountDto> _cache =
        new(memory, clock, "CartCount:", TimeSpan.FromMinutes(1));
    private readonly Dictionary<CommerceRole, Task<int?>> _pending = [];

    internal void Prefetch(CoopMarketApiClient api)
    {
        if (accessor.HttpContext is { } context && ActiveCommerceSession.TryGetCurrentRole(context, cookie) is { } role)
            _ = GetAsync(api, role);
    }

    internal Task<int?> GetAsync(CoopMarketApiClient api, CommerceRole role)
    {
        if (_pending.TryGetValue(role, out var existing))
            return existing;

        var context = accessor.HttpContext!;
        string? key = Key(context, role);
        if (key is not null && !MemberCacheRequest.BypassesCache(context.Request) && _cache.TryGet(key, out var cached))
            return Task.FromResult<int?>(cached.Count);

        return _pending[role] = FetchAsync(api, key, context.RequestAborted);
    }

    private async Task<int?> FetchAsync(CoopMarketApiClient api, string? key, CancellationToken aborted)
    {
        long generation = _cache.CaptureGeneration();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var result = await api.CountCartAsync(timeout.Token);
            if (key is not null && result.Value is { } count)
                _cache.SetIfCurrent(generation, key, count);
            return result.Value?.Count;
        }
        catch (OperationCanceledException) when (!aborted.IsCancellationRequested)
        {
            return null;
        }
    }

    internal long CaptureGeneration() => _cache.CaptureGeneration();

    internal void Seed(CommerceRole role, CartDto? cart, long generation)
    {
        int? count = cart?.Sellers.Sum(seller => seller.Lines.Length);
        _pending[role] = Task.FromResult(count);
        if (count.HasValue && Key(accessor.HttpContext!, role) is { } key)
            _cache.SetIfCurrent(generation, key, new CartCountDto(count.Value));
    }

    internal void Invalidate()
    {
        if (accessor.HttpContext is not { } context || ActiveCommerceSession.TryGetCurrentRole(context, cookie) is not { } role)
            return;
        _pending.Remove(role);
        if (Key(context, role) is { } key)
            _cache.Invalidate(key);
    }

    private static string? Key(HttpContext context, CommerceRole role) =>
        MemberCacheRequest.SubjectOf(context.User) is { } subject ? $"{(int)role}:{subject}" : null;
}
