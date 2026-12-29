using System.Collections.Frozen;
using CoopMarket.Api.Modules.Catalogue.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Api.Modules.Catalogue;

/// <summary>Category names and parents are immutable. Refresh early for a product added on a different replica.</summary>
internal sealed class CategoryTreeCache(IMemoryCache memory) : IDisposable
{
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly Lock _gate = new();
    private long _generation;

    internal async Task<FrozenDictionary<Guid, Category>> GetAsync(
        CatalogueDbContext db, Guid? categoryId, CancellationToken token)
    {
        if (memory.TryGetValue(this, out FrozenDictionary<Guid, Category>? tree) && (categoryId is null || tree!.ContainsKey(categoryId.Value)))
            return tree!;

        await _loading.WaitAsync(token);
        try
        {
            if (memory.TryGetValue(this, out tree) && (categoryId is null || tree!.ContainsKey(categoryId.Value)))
                return tree!;

            long generation = Volatile.Read(ref _generation);
            tree = (await db.Categories.AsNoTracking().ToArrayAsync(token)).ToFrozenDictionary(c => c.Id);
            lock (_gate)
            {
                if (_generation == generation)
                    memory.Set(this, tree, TimeSpan.FromMinutes(2));
            }
            return tree!;
        }
        finally
        {
            _loading.Release();
        }
    }

    internal void Invalidate()
    {
        lock (_gate)
        {
            _generation++;
            memory.Remove(this);
        }
    }

    public void Dispose() => _loading.Dispose();
}
