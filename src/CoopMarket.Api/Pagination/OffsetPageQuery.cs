using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Pagination;

internal static class OffsetPageQuery
{
    public static async Task<(IReadOnlyList<T> Items, bool HasMore)> ToOffsetPageAsync<T>(
        this IQueryable<T> query, int page, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ArgumentOutOfRangeException.ThrowIfEqual(pageSize, int.MaxValue);

        int safePage = Math.Clamp(page, 1, int.MaxValue / pageSize);
        List<T> found = await query
            .Skip((safePage - 1) * pageSize)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        bool hasMore = found.Count > pageSize;
        if (hasMore)
            found.RemoveAt(pageSize);

        return (found, hasMore);
    }
}
