using System.Collections;
using System.Linq.Expressions;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.UnitTests;

public sealed class OffsetPageQueryTests
{
    [Fact]
    public async Task Should_ReturnFirstPageAndHasMoreTrue_When_MoreItemsExist()
    {
        IQueryable<int> query = new AsyncTestQuery<int>([1, 2, 3, 4, 5]);

        (IReadOnlyList<int> items, bool hasMore) = await query.ToOffsetPageAsync(page: 1, pageSize: 2, CancellationToken.None);

        Assert.Equal([1, 2], items);
        Assert.True(hasMore);
    }

    [Fact]
    public async Task Should_ReturnExactPageAndHasMoreFalse_When_ItemCountMatchesPageBoundary()
    {
        IQueryable<int> query = new AsyncTestQuery<int>([1, 2, 3, 4]);

        (IReadOnlyList<int> items, bool hasMore) = await query.ToOffsetPageAsync(page: 2, pageSize: 2, CancellationToken.None);

        Assert.Equal([3, 4], items);
        Assert.False(hasMore);
    }

    [Fact]
    public async Task Should_ReturnEmptyAndHasMoreFalse_When_SourceIsEmpty()
    {
        IQueryable<int> query = new AsyncTestQuery<int>([]);

        (IReadOnlyList<int> items, bool hasMore) = await query.ToOffsetPageAsync(page: 1, pageSize: 10, CancellationToken.None);

        Assert.Empty(items);
        Assert.False(hasMore);
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Should_ClampPageToFirstPage_When_PageIsLessThanOne(int page)
    {
        IQueryable<int> query = new AsyncTestQuery<int>([10, 20, 30]);

        (IReadOnlyList<int> items, bool hasMore) = await query.ToOffsetPageAsync(page, pageSize: 2, CancellationToken.None);

        Assert.Equal([10, 20], items);
        Assert.True(hasMore);
    }

    [Fact]
    public async Task Should_ClampLargePageWithoutOverflow_When_PageIsIntMaxValue()
    {
        IQueryable<int> query = new AsyncTestQuery<int>([1, 2, 3]);

        (IReadOnlyList<int> items, bool hasMore) = await query.ToOffsetPageAsync(int.MaxValue, pageSize: 20, CancellationToken.None);

        Assert.Empty(items);
        Assert.False(hasMore);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MaxValue)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_PageSizeIsInvalid(int pageSize)
    {
        IQueryable<int> query = new AsyncTestQuery<int>([1, 2, 3]);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => query.ToOffsetPageAsync(page: 1, pageSize, CancellationToken.None));
    }

    [Fact]
    public async Task Should_ThrowOperationCanceledException_When_CancellationIsRequested()
    {
        IQueryable<int> query = new AsyncTestQuery<int>([1, 2, 3]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => query.ToOffsetPageAsync(page: 1, pageSize: 2, cts.Token));
    }

    private sealed class AsyncTestQuery<T> : IOrderedQueryable<T>, IAsyncEnumerable<T>
    {
        private readonly IQueryable<T> _inner;

        public AsyncTestQuery(IEnumerable<T> items)
            : this(items.AsQueryable())
        {
        }

        public AsyncTestQuery(IQueryable<T> inner)
        {
            _inner = inner;
            Provider = new AsyncTestQueryProvider(inner.Provider);
        }

        public Type ElementType => typeof(T);

        public Expression Expression => _inner.Expression;

        public IQueryProvider Provider { get; }

        public IEnumerator<T> GetEnumerator() => _inner.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AsyncTestEnumerator<T>(_inner.GetEnumerator(), cancellationToken);
        }
    }

    private sealed class AsyncTestQueryProvider(IQueryProvider inner) : IQueryProvider
    {
        public IQueryable CreateQuery(Expression expression) =>
            inner.CreateQuery(expression);

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) =>
            new AsyncTestQuery<TElement>(inner.CreateQuery<TElement>(expression));

        public object? Execute(Expression expression) =>
            inner.Execute(expression);

        public TResult Execute<TResult>(Expression expression) =>
            inner.Execute<TResult>(expression);
    }

    private sealed class AsyncTestEnumerator<T>(IEnumerator<T> inner, CancellationToken cancellationToken) : IAsyncEnumerator<T>
    {
        public T Current => inner.Current;

        public ValueTask DisposeAsync()
        {
            inner.Dispose();
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> MoveNextAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(inner.MoveNext());
        }
    }
}
