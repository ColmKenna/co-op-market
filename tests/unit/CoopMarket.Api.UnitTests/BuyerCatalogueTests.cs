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
        Assert.Empty(EmptySearch.ValidationErrors());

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

        Assert.Empty(valid.ValidationErrors());
    }

    [Fact]
    public void Should_RejectQueryOver160Characters_When_SearchInputValidated() =>
        Assert.Contains("q", (EmptySearch with { Q = new string('a', 161) }).ValidationErrors());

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

        Assert.NotEmpty(input.ValidationErrors());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Should_RejectNonPositiveMoq_When_SearchInputValidated(int moq) =>
        Assert.Contains("moq", (EmptySearch with { Moq = moq }).ValidationErrors());

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public void Should_ValidateRatingBounds_When_SearchInputValidated(int rating, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Rating = rating }).ValidationErrors().Count == 0);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1_000_000, true)]
    [InlineData(1_000_001, false)]
    public void Should_ValidatePageNumberBounds_When_SearchInputValidated(int number, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Number = number }).ValidationErrors().Count == 0);

    [Theory]
    [InlineData("Wholesaler", true)]
    [InlineData("Retailer", true)]
    [InlineData("Customer", false)]
    [InlineData("wholesaler", false)]
    public void Should_ValidateSellerFilter_When_SearchInputValidated(string seller, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Seller = seller }).ValidationErrors().Count == 0);

    [Theory]
    [InlineData("available", true)]
    [InlineData("out", true)]
    [InlineData("low", false)]
    [InlineData("Available", false)]
    public void Should_ValidateStockFilter_When_SearchInputValidated(string stock, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Stock = stock }).ValidationErrors().Count == 0);

    [Theory]
    [InlineData("collection", true)]
    [InlineData("Cork", true)]
    [InlineData("Dublin", true)]
    [InlineData("Atlantis", false)]
    [InlineData("cork", false)]
    public void Should_ValidateCountyFilter_When_SearchInputValidated(string county, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { County = county }).ValidationErrors().Count == 0);

    [Theory]
    [InlineData("relevance", true)]
    [InlineData("price", true)]
    [InlineData("highest", true)]
    [InlineData("rating", true)]
    [InlineData("newest", true)]
    [InlineData("oldest", false)]
    [InlineData("Price", false)]
    public void Should_ValidateSortOption_When_SearchInputValidated(string sort, bool expected) =>
        Assert.Equal(expected, (EmptySearch with { Sort = sort }).ValidationErrors().Count == 0);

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

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    [Fact]
    public void Should_CountProductsAcrossAncestorsAndSkipHiddenSellers_When_CountByCategoryCalled()
    {
        Category root = new() { Id = Guid.NewGuid(), Name = "Produce" };
        Category child = new() { Id = Guid.NewGuid(), ParentId = root.Id, Name = "Roots" };
        Dictionary<Guid, Category> categories = new() { [root.Id] = root, [child.Id] = child };
        Guid visibleBusiness = Guid.NewGuid();
        Guid hiddenBusiness = Guid.NewGuid();
        Dictionary<(Guid, CommerceRole), VisibleSeller> sellers = new()
        {
            [(visibleBusiness, CommerceRole.Wholesaler)] = CreateSeller(visibleBusiness, CommerceRole.Wholesaler, "Farm")
        };
        BuyerCatalogue.ProductGroup[] groups =
        [
            new(visibleBusiness, CommerceRole.Wholesaler, child.Id, 3),
            new(visibleBusiness, CommerceRole.Wholesaler, root.Id, 2),
            new(hiddenBusiness, CommerceRole.Wholesaler, child.Id, 4),
            new(visibleBusiness, CommerceRole.Wholesaler, Guid.NewGuid(), 1)
        ];

        Dictionary<Guid, int> counts = BuyerCatalogue.CountByCategory(groups, sellers, categories);

        Assert.Equal(5, counts[root.Id]);
        Assert.Equal(3, counts[child.Id]);
    }

    [Fact]
    public void Should_FilterByCategoryMoqStockSellerAndText_When_ApplyFiltersCalled()
    {
        Category root = new() { Id = Guid.NewGuid(), Name = "Produce" };
        Category child = new() { Id = Guid.NewGuid(), ParentId = root.Id, Name = "Roots" };
        Category other = new() { Id = Guid.NewGuid(), Name = "Dairy" };
        Dictionary<Guid, Category> categories = new() { [root.Id] = root, [child.Id] = child, [other.Id] = other };
        BuyerCatalogue.CategoryPath[] paths = categories.Values
            .Select(c => new BuyerCatalogue.CategoryPath(c.Id, BuyerCatalogue.Ancestors(c, categories))).ToArray();

        Product matching = CreateProduct("Carrots", child, CommerceRole.Wholesaler, moq: 5, available: 10, reserved: 0, brand: "Glen", tags: "organic");
        Product outOfStock = CreateProduct("Parsnips", child, CommerceRole.Wholesaler, moq: 5, available: 5, reserved: 5);
        Product highMoq = CreateProduct("Turnips", child, CommerceRole.Wholesaler, moq: 20, available: 30, reserved: 0);
        Product retailOnly = CreateProduct("Carrots", child, CommerceRole.Retailer, moq: 1, available: 10, reserved: 0);
        Product wrongCategory = CreateProduct("Milk", other, CommerceRole.Wholesaler, moq: 1, available: 10, reserved: 0);
        IQueryable<Product> all = new[] { matching, outOfStock, highMoq, retailOnly, wrongCategory }.AsQueryable();

        SearchInput filters = EmptySearch with
        {
            Category = root.Id,
            Moq = 5,
            Stock = "available",
            Seller = "Wholesaler",
            Q = "Glen organic Roots"
        };

        Product[] filtered = BuyerCatalogue.ApplyFilters(all, filters, filters.Q!, paths, db: null).ToArray();
        Assert.Equal([matching.Id], filtered.Select(p => p.Id));

        Product[] outFiltered = BuyerCatalogue.ApplyFilters(all, EmptySearch with { Stock = "out" }, "", paths, db: null).ToArray();
        Assert.Equal([outOfStock.Id], outFiltered.Select(p => p.Id));
    }

    [Fact]
    public void Should_FilterByPriceAndExcludeAllWhenRatingFilterIsSet_When_BuildSearchCardsCalled()
    {
        Category cat = new() { Id = Guid.NewGuid(), Name = "Produce" };
        Guid businessId = Guid.NewGuid();
        VisibleSeller seller = CreateSeller(businessId, CommerceRole.Wholesaler, "Farm", noVat: false);
        Dictionary<(Guid, CommerceRole), VisibleSeller> sellers = new() { [(businessId, CommerceRole.Wholesaler)] = seller };

        Product cheap = CreateProduct("Carrots", cat, CommerceRole.Wholesaler, businessId: businessId, unitPrice: 5m);
        Product pricey = CreateProduct("Truffles", cat, CommerceRole.Wholesaler, businessId: businessId, unitPrice: 50m);
        Product hidden = CreateProduct("Hidden", cat, CommerceRole.Wholesaler, businessId: Guid.NewGuid(), unitPrice: 5m);
        BuyerCatalogue.ProductCandidate[] candidates =
        [
            new(cheap, Guid.NewGuid()),
            new(pricey, Guid.NewGuid()),
            new(hidden, Guid.NewGuid())
        ];
        DateOnly today = new(2026, 6, 1);

        Dictionary<(Guid BusinessId, CommerceRole Role), RatingSummary> noRatings = [];

        List<SearchCard> withinPrice = BuyerCatalogue.BuildSearchCards(
            candidates, sellers, noRatings, EmptySearch with { Min = 4m, Max = 10m }, CommerceRole.Retailer, today);
        SearchCard card = Assert.Single(withinPrice);
        Assert.Equal(cheap.Id, card.Id);
        Assert.Null(card.Rating);

        List<SearchCard> ratingFiltered = BuyerCatalogue.BuildSearchCards(
            candidates, sellers, noRatings, EmptySearch with { Rating = 1 }, CommerceRole.Retailer, today);
        Assert.Empty(ratingFiltered);

        Dictionary<(Guid BusinessId, CommerceRole Role), RatingSummary> ratings = new()
        {
            [(businessId, CommerceRole.Wholesaler)] = new(4, 4.5m)
        };
        List<SearchCard> ratedMatches = BuyerCatalogue.BuildSearchCards(
            candidates, sellers, ratings, EmptySearch with { Min = 4m, Max = 10m, Rating = 4 }, CommerceRole.Retailer, today);
        SearchCard ratedCard = Assert.Single(ratedMatches);
        Assert.Equal(4.5m, ratedCard.Rating);

        List<SearchCard> ratingTooHigh = BuyerCatalogue.BuildSearchCards(
            candidates, sellers, ratings, EmptySearch with { Rating = 5 }, CommerceRole.Retailer, today);
        Assert.Empty(ratingTooHigh);
    }

    [Theory]
    [InlineData("price", new[] { "Cheap", "Mid", "Expensive" })]
    [InlineData("highest", new[] { "Expensive", "Mid", "Cheap" })]
    [InlineData("newest", new[] { "Mid", "Expensive", "Cheap" })]
    [InlineData("relevance", new[] { "Mid", "Mid-range", "Cheap" })]
    public void Should_OrderCardsAccordingToSortOption_When_SortCardsCalled(string sort, string[] expectedNames)
    {
        DateTimeOffset t1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = t1.AddDays(1);
        DateTimeOffset t3 = t1.AddDays(2);
        SearchCard[] cards = sort == "relevance"
            ?
            [
                CreateCard("Cheap", 5m, t1),
                CreateCard("Mid-range", 10m, t2),
                CreateCard("Mid", 15m, t3)
            ]
            :
            [
                CreateCard("Expensive", 20m, t2),
                CreateCard("Cheap", 5m, t1),
                CreateCard("Mid", 10m, t3)
            ];

        string[] ordered = BuyerCatalogue.SortCards(cards, sort, query: "Mid")
            .ThenBy(c => c.Name)
            .Select(c => c.Name)
            .ToArray();

        Assert.Equal(expectedNames, ordered);
    }

    [Fact]
    public void Should_PaginateAt24ItemsAndReportHasMore_When_BuildSearchResponseCalled()
    {
        DateTimeOffset now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        SearchCard[] cards = Enumerable.Range(1, 30)
            .Select(i => CreateCard($"Item {i:D2}", i, now))
            .ToArray();
        IOrderedEnumerable<SearchCard> sorted = BuyerCatalogue.SortCards(cards, "price", "");

        object page1 = BuyerCatalogue.BuildSearchResponse(sorted, cards.Length, number: 1, paths: [], counts: []);
        object page2 = BuyerCatalogue.BuildSearchResponse(sorted, cards.Length, number: 2, paths: [], counts: []);

        Assert.Equal(24, GetProperty<SearchCard[]>(page1, "Products").Length);
        Assert.Equal(30, GetProperty<int>(page1, "Total"));
        Assert.True(GetProperty<bool>(page1, "HasMore"));

        SearchCard[] page2Products = GetProperty<SearchCard[]>(page2, "Products");
        Assert.Equal(6, page2Products.Length);
        Assert.Equal("Item 25", page2Products[0].Name);
        Assert.False(GetProperty<bool>(page2, "HasMore"));
    }

    private static T GetProperty<T>(object instance, string name) =>
        (T)instance.GetType().GetProperty(name)!.GetValue(instance)!;

    private static SearchCard CreateCard(string name, decimal price, DateTimeOffset publishedAtUtc) =>
        new(Guid.NewGuid(), name, Guid.NewGuid(), "Farm", CommerceRole.Wholesaler, null, price, "Excludes VAT", false, "box", 1, "In stock", publishedAtUtc);

    private static VisibleSeller CreateSeller(Guid id, CommerceRole role, string name, bool noVat = false) =>
        new(id, role, name, "hello@example.ie", noVat, noVat ? null : "IE1234567T", "1 Main St", null, "Cork", null, DateTimeOffset.UnixEpoch, null);

    private static Product CreateProduct(
        string name, Category category, CommerceRole role,
        Guid? businessId = null, int moq = 1, int available = 10, int reserved = 0,
        decimal unitPrice = 10m, string? brand = null, string? tags = null) => new()
    {
        Id = Guid.NewGuid(),
        BusinessId = businessId ?? Guid.NewGuid(),
        SellerRole = role,
        Name = name,
        Description = "Fresh produce",
        Sku = name,
        Unit = "box",
        Brand = brand,
        Tags = tags,
        MinimumOrderQuantity = moq,
        CategoryId = category.Id,
        Category = category,
        State = ProductState.Active,
        Available = available,
        Reserved = reserved,
        UnitPrice = unitPrice,
        VatRate = 23m
    };

    private static async Task<IResult> InvokeSearchAsync(
        SearchInput input, HttpContext context, CatalogueDbContext db, IMemberDirectory members)
    {
        MethodInfo method = typeof(BuyerCatalogue).GetMethod("SearchAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        BuyerSellers visible = new(new StubCommerceDirectory(), new StubBuyerAccounts());
        object?[] args = [input, context, db, visible, new StubRatings(), members, new FakeTimeProvider(), CancellationToken.None];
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
        public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected lookup of a represented business.");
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

    private sealed class StubRatings : IRatings
    {
        public Task<Dictionary<(Guid BusinessId, CommerceRole Role), RatingSummary>> SummarizeSellersAsync(
            IReadOnlyCollection<Guid> businessIds, CancellationToken token) =>
            Task.FromResult(new Dictionary<(Guid BusinessId, CommerceRole Role), RatingSummary>());
        public Task<RatingPage> FindAboutSellerAsync(Guid businessId, CommerceRole role, int page, CancellationToken token) =>
            throw new NotImplementedException();
        public Task<ReportedRating?> FindAsync(Guid id, CancellationToken token) => throw new NotImplementedException();
        public Task TakeDownAsync(Guid id, CancellationToken token) => throw new NotImplementedException();
    }
}
