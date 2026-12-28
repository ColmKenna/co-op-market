using System.Data.Common;
using System.Reflection;
using System.Security.Claims;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class BuyerCatalogueTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly SearchInput EmptySearch = new(null, null, null, null, null, null, null, null, null, null, null);

    [Fact]
    public void Should_BeValid_When_SearchInputHasAllNulls() =>
        Assert.True(EmptySearch.IsValid());

    [Fact]
    public void Should_BeValid_When_SearchInputValuesAreAtAllowedBoundaries()
    {
        SearchInput valid = new(
            Q: new string('a', 160),
            Min: 0m,
            Max: 0m,
            Moq: 1,
            Rating: 5,
            Category: Guid.NewGuid(),
            Seller: "Wholesaler",
            Stock: "available",
            County: "Cork",
            Sort: "newest",
            Number: 1_000_000);

        Assert.True(valid.IsValid());
    }

    [Fact]
    public void Should_RejectQueryOver160Characters_When_SearchInputValidated() =>
        Assert.False((EmptySearch with { Q = new string('a', 161) }).IsValid());

    [Theory]
    [InlineData(-0.01, null)]
    [InlineData(null, -0.01)]
    [InlineData(10.0, 5.0)]
    public void Should_RejectInvalidPriceRange_When_SearchInputValidated(double? min, double? max)
    {
        SearchInput input = EmptySearch with
        {
            Min = min is { } lo ? (decimal)lo : null,
            Max = max is { } hi ? (decimal)hi : null
        };

        Assert.False(input.IsValid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Should_RejectNonPositiveMoq_When_SearchInputValidated(int moq) =>
        Assert.False((EmptySearch with { Moq = moq }).IsValid());

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public void Should_ValidateRatingBounds_When_SearchInputValidated(int rating, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Rating = rating }).IsValid());

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1_000_000, true)]
    [InlineData(1_000_001, false)]
    public void Should_ValidatePageNumberBounds_When_SearchInputValidated(int number, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Number = number }).IsValid());

    [Theory]
    [InlineData("Wholesaler", true)]
    [InlineData("Retailer", true)]
    [InlineData("Customer", false)]
    [InlineData("wholesaler", false)]
    public void Should_ValidateSellerFilter_When_SearchInputValidated(string seller, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Seller = seller }).IsValid());

    [Theory]
    [InlineData("available", true)]
    [InlineData("out", true)]
    [InlineData("low", false)]
    [InlineData("Available", false)]
    public void Should_ValidateStockFilter_When_SearchInputValidated(string stock, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Stock = stock }).IsValid());

    [Theory]
    [InlineData("collection", true)]
    [InlineData("Cork", true)]
    [InlineData("Dublin", true)]
    [InlineData("Atlantis", false)]
    [InlineData("cork", false)]
    public void Should_ValidateCountyFilter_When_SearchInputValidated(string county, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { County = county }).IsValid());

    [Theory]
    [InlineData("relevance", true)]
    [InlineData("price", true)]
    [InlineData("highest", true)]
    [InlineData("rating", true)]
    [InlineData("newest", true)]
    [InlineData("oldest", false)]
    [InlineData("Price", false)]
    public void Should_ValidateSortOption_When_SearchInputValidated(string sort, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Sort = sort }).IsValid());

    [Fact]
    public void Should_ReturnSingleCategory_When_AncestorsCalledOnRoot()
    {
        Category root = new() { Id = Guid.NewGuid(), Name = "Produce" };
        Dictionary<Guid, Category> map = new() { [root.Id] = root };

        Category[] chain = BuyerCatalogue.Ancestors(root, map);

        Assert.Equal([root], chain);
    }

    [Fact]
    public void Should_ReturnRootToLeafOrder_When_AncestorsCalledOnNestedCategory()
    {
        Category root = new() { Id = Guid.NewGuid(), Name = "Food" };
        Category middle = new() { Id = Guid.NewGuid(), ParentId = root.Id, Name = "Produce" };
        Category leaf = new() { Id = Guid.NewGuid(), ParentId = middle.Id, Name = "Roots" };
        Dictionary<Guid, Category> map = new()
        {
            [root.Id] = root,
            [middle.Id] = middle,
            [leaf.Id] = leaf
        };

        Category[] chain = BuyerCatalogue.Ancestors(leaf, map);

        Assert.Equal(["Food", "Produce", "Roots"], chain.Select(c => c.Name));
    }

    [Fact]
    public async Task Should_ReturnForbidWithoutQueryingDatabase_When_SearchAsyncHasNoActiveRole()
    {
        RecordingDatabaseInterceptor interceptor = new();
        await using CatalogueDbContext db = CreateDbContext(interceptor);
        DefaultHttpContext context = CreateHttpContext(role: null);

        IResult result = await InvokeSearchAsync(EmptySearch, context, db, new FakeMemberDirectory(new MemberSummary(Guid.NewGuid(), "Alice", null)));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnForbidWithoutQueryingDatabase_When_SearchAsyncCannotFindMember()
    {
        RecordingDatabaseInterceptor interceptor = new();
        await using CatalogueDbContext db = CreateDbContext(interceptor);
        DefaultHttpContext context = CreateHttpContext(role: CommerceRole.Customer);

        IResult result = await InvokeSearchAsync(EmptySearch, context, db, new FakeMemberDirectory(null));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnBadRequestWithoutQueryingDatabase_When_SearchAsyncReceivesInvalidInput()
    {
        RecordingDatabaseInterceptor interceptor = new();
        await using CatalogueDbContext db = CreateDbContext(interceptor);
        DefaultHttpContext context = CreateHttpContext(role: CommerceRole.Retailer);
        SearchInput invalid = EmptySearch with { Min = 10m, Max = 5m };

        IResult result = await InvokeSearchAsync(invalid, context, db, new FakeMemberDirectory(new MemberSummary(Guid.NewGuid(), "Bob", null)));

        Assert.IsType<BadRequest>(result);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    private static async Task<IResult> InvokeSearchAsync(
        SearchInput input, HttpContext context, CatalogueDbContext db, IMemberDirectory members)
    {
        MethodInfo method = typeof(BuyerCatalogue).GetMethod("SearchAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        BuyerSellers visible = new(new StubCommerceDirectory(), new StubBuyerAccounts());
        object?[] args = [input, context, db, visible, members, new FakeTimeProvider(), CancellationToken.None];
        return await (Task<IResult>)method.Invoke(null, args)!;
    }

    private static DefaultHttpContext CreateHttpContext(CommerceRole? role)
    {
        DefaultHttpContext context = new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "buyer-account")], "Test"))
        };
        if (role is { } active)
        {
            FieldInfo keyField = typeof(CommerceRoleGate).GetField("ActiveRoleItemKey", BindingFlags.Static | BindingFlags.NonPublic)!;
            context.Items[keyField.GetValue(null)!] = active;
        }
        return context;
    }

    private static CatalogueDbContext CreateDbContext(RecordingDatabaseInterceptor interceptor)
    {
        DbContextOptions<CatalogueDbContext> options = new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        return new CatalogueDbContext(options);
    }

    private sealed class RecordingDatabaseInterceptor : DbConnectionInterceptor
    {
        private int _databaseAttempts;

        public int DatabaseAttempts => Volatile.Read(ref _databaseAttempts);

        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new InvalidOperationException("Unexpected database access.");
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new InvalidOperationException("Unexpected database access.");
        }
    }

    private sealed class FakeMemberDirectory(MemberSummary? signedIn) : IMemberDirectory
    {
        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<MemberSummary?>(null);
        public Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());
        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());
        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult(signedIn);
    }

    private sealed class StubCommerceDirectory : ICommerceDirectory
    {
        public Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token) => Task.FromResult<List<VisibleSeller>>([]);
        public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) => throw new NotImplementedException();
        public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) => Task.FromResult<SellerBusiness?>(null);
        public Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token) => throw new NotImplementedException();
        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class StubBuyerAccounts : IBuyerAccounts
    {
        public Task<HashSet<Guid>> FindSellersBlockingAsync(Guid buyerId, CancellationToken token) => Task.FromResult<HashSet<Guid>>([]);
        public Task<HashSet<(Guid BusinessId, Guid BuyerId)>> FindBlockedAsync(
            Guid[] businessIds, Guid[] buyerIds, CancellationToken token) => throw new NotImplementedException();
    }
}
