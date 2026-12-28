using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>
///     Manages generation- and epoch-guarded per-member entries in an <see cref="IMemoryCache" /> so stale in-flight
///     fetches cannot overwrite newer state after invalidation or write-through updates.
/// </summary>
internal sealed class GenerationGuardedMemberCache<T>(
    IMemoryCache cache,
    TimeProvider timeProvider,
    string keyPrefix,
    TimeSpan duration)
    where T : class
{
    // Keyed per closed generic type T and per IMemoryCache instance so different caches and parallel tests stay isolated.
    private static readonly ConditionalWeakTable<IMemoryCache, CacheState> States = new();

    private CacheState State => States.GetOrCreateValue(cache);

    /// <summary>Captures the current invalidation generation before starting an asynchronous fetch.</summary>
    public long CaptureGeneration() => Volatile.Read(ref State.Generation);

    /// <summary>Reads a fresh, current-epoch cached entry for the given account <c>sub</c> claim.</summary>
    public bool TryGet(string subject, [NotNullWhen(true)] out T? value)
    {
        long epoch = Volatile.Read(ref State.Epoch);
        if (cache.TryGetValue(CacheKey(subject), out CachedEntry? cached) &&
            cached is not null &&
            cached.Epoch == epoch &&
            cached.ExpiresAtUtc > timeProvider.GetUtcNow())
        {
            value = cached.Value;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Stores a fetched value only when no invalidation or write-through occurred since <paramref name="generation" />.</summary>
    public void SetIfCurrent(long generation, string subject, T value)
    {
        DateTimeOffset expiresAtUtc = timeProvider.GetUtcNow().Add(duration);
        CacheState state = State;
        lock (state.Lock)
        {
            if (generation == state.Generation)
                cache.Set(CacheKey(subject), new CachedEntry(value, expiresAtUtc, state.Epoch), duration);
        }
    }

    /// <summary>Advances the generation and writes through an updated value for the given account.</summary>
    public void SetAndAdvance(string subject, T value)
    {
        DateTimeOffset expiresAtUtc = timeProvider.GetUtcNow().Add(duration);
        CacheState state = State;
        lock (state.Lock)
        {
            Interlocked.Increment(ref state.Generation);
            cache.Set(CacheKey(subject), new CachedEntry(value, expiresAtUtc, state.Epoch), duration);
        }
    }

    /// <summary>Advances the generation and evicts any cached entry for the given account <c>sub</c> claim.</summary>
    public void Invalidate(string subject)
    {
        if (string.IsNullOrEmpty(subject))
            return;

        CacheState state = State;
        lock (state.Lock)
        {
            Interlocked.Increment(ref state.Generation);
            cache.Remove(CacheKey(subject));
        }
    }

    /// <summary>Advances the generation and epoch so all cached entries and in-flight reads for this cache are invalidated.</summary>
    public void InvalidateAll()
    {
        CacheState state = State;
        lock (state.Lock)
        {
            Interlocked.Increment(ref state.Generation);
            Interlocked.Increment(ref state.Epoch);
        }
    }

    private string CacheKey(string subject) => $"{keyPrefix}{subject}";

    private sealed record CachedEntry(T Value, DateTimeOffset ExpiresAtUtc, long Epoch);

    private sealed class CacheState
    {
        public Lock Lock { get; } = new();
        public long Generation;
        public long Epoch;
    }
}
