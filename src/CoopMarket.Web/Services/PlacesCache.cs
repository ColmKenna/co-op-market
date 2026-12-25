using System.Net;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>Caches the immutable list of places in web memory and coalesces concurrent misses.</summary>
public sealed class PlacesCache(IMemoryCache memoryCache, TimeProvider? timeProvider = null) : IDisposable
{
    /// <summary>How long the list of places stays cached in memory before refreshing from the API.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromHours(24);

    private const string CacheKey = "Places:All";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    /// <summary>
    ///     Returns cached places when available, otherwise runs <paramref name="fetch" /> under a single-flight lock and
    ///     caches successful non-null responses.
    /// </summary>
    public async Task<ApiResult<string[]>> GetOrFetchAsync(
        Func<CancellationToken, Task<ApiResult<string[]>>> fetch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TryGetCached(out string[]? cached))
            return new ApiResult<string[]>(HttpStatusCode.OK, cached);

        await _fetchLock.WaitAsync(cancellationToken);
        try
        {
            if (TryGetCached(out cached))
                return new ApiResult<string[]>(HttpStatusCode.OK, cached);

            ApiResult<string[]> result = await fetch(cancellationToken);
            if (result.Status is { } status &&
                (int)status is >= 200 and <= 299 &&
                result.Value is { } places)
            {
                DateTimeOffset expiresAtUtc = _timeProvider.GetUtcNow().Add(CacheDuration);
                memoryCache.Set(CacheKey, new CachedPlaces(places, expiresAtUtc), CacheDuration);
            }

            return result;
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    public void Dispose() => _fetchLock.Dispose();

    private bool TryGetCached(out string[]? places)
    {
        if (memoryCache.TryGetValue(CacheKey, out CachedPlaces? cached) &&
            cached is not null &&
            cached.ExpiresAtUtc > _timeProvider.GetUtcNow())
        {
            places = cached.Names;
            return true;
        }

        places = null;
        return false;
    }

    private sealed record CachedPlaces(string[] Names, DateTimeOffset ExpiresAtUtc);
}
