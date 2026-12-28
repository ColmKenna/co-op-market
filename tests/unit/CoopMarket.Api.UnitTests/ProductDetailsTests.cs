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

public sealed class ProductDetailsTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";

    [Fact]
    public async Task Should_ReturnForbidWithoutQueryingDatabase_When_GetAsyncHasNoActiveRole()
    {
        RecordingDatabaseInterceptor interceptor = new();
        await using CatalogueDbContext db = CreateDbContext(interceptor);
        DefaultHttpContext context = CreateHttpContext(role: null);

        IResult result = await InvokeGetAsync(
            Guid.NewGuid(), quantity: null, context, db,
            new FakeMemberDirectory(new MemberSummary(Guid.NewGuid(), "Alice", null)));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnForbidWithoutQueryingDatabase_When_GetAsyncCannotFindMember()
    {
        RecordingDatabaseInterceptor interceptor = new();
        await using CatalogueDbContext db = CreateDbContext(interceptor);
        DefaultHttpContext context = CreateHttpContext(role: CommerceRole.Customer);

        IResult result = await InvokeGetAsync(
            Guid.NewGuid(), quantity: 5, context, db,
            new FakeMemberDirectory(null));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnForbidWithoutQueryingDatabase_When_GetSellerAsyncCannotFindMember()
    {
        RecordingDatabaseInterceptor interceptor = new();
        await using CatalogueDbContext db = CreateDbContext(interceptor);
        DefaultHttpContext context = CreateHttpContext(role: CommerceRole.Customer);

        IResult result = await InvokeGetSellerAsync(
            Guid.NewGuid(), CommerceRole.Wholesaler, context, db,
            new FakeMemberDirectory(null));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, interceptor.DatabaseAttempts);
    }

    [Theory]
    [InlineData(null, 5, 5)]
    [InlineData(5, 5, 5)]
    [InlineData(12, 5, 12)]
    [InlineData(4, 5, null)]
    [InlineData(0, 1, null)]
    public void Should_ResolveQuantityAgainstMinimumOrderQuantity_When_ResolveQuantityCalled(
        int? requested, int minimumOrderQuantity, int? expected) =>
        Assert.Equal(expected, ProductDetails.ResolveQuantity(requested, minimumOrderQuantity));

    [Fact]
    public void Should_BuildExpectedPayloadAndBreadcrumbs_When_BuildDetailsPayloadCalled()
    {
        Category root = new() { Id = Guid.NewGuid(), Name = "Produce" };
        Category child = new() { Id = Guid.NewGuid(), ParentId = root.Id, Name = "Roots" };
        Dictionary<Guid, Category> categories = new() { [root.Id] = root, [child.Id] = child };
        Guid businessId = Guid.NewGuid();
        Guid imageId = Guid.NewGuid();
        Product product = new()
        {
            Id = Guid.NewGuid(),
            BusinessId = businessId,
            SellerRole = CommerceRole.Wholesaler,
            Name = "Carrots",
            Description = "Grown outdoors",
            Sku = "CAR-1",
            Unit = "box",
            Brand = "Glen",
            Highlights = "Hand picked",
            Specifications = "Box of twelve",
            MinimumOrderQuantity = 5,
            IsFinalSale = true,
            CategoryId = child.Id,
            Category = child,
            Available = 25,
            UnitPrice = 10m,
            VatRate = 23m
        };
        VisibleSeller business = new(
            businessId, CommerceRole.Wholesaler, "Market farm", "farm@example.ie",
            false, "IE1234567T", "2 Main Street", null, "Cobh", null, DateTimeOffset.UnixEpoch, null);
        ProductDetails.SellerProfile seller = new(business, true, new Dictionary<string, decimal> { ["Cork"] = 0m }, new RatingSummary(3, 4.5m));
        BuyerPrice price = ProductPricing.Quote(product, CommerceRole.Retailer, 5, false, new DateOnly(2026, 6, 1));

        object payload = ProductDetails.BuildDetailsPayload(
            product, seller, [imageId], units: 5, subscribed: true, isYours: false, price, categories);

        Assert.Equal(product.Id, GetProperty<Guid>(payload, "Id"));
        Assert.Equal("Carrots", GetProperty<string>(payload, "Name"));
        Assert.True(GetProperty<bool>(payload, "IsFinalSale"));
        Assert.Equal(5, GetProperty<int>(payload, "Quantity"));
        Assert.True(GetProperty<bool>(payload, "Subscribed"));
        Assert.False(GetProperty<bool>(payload, "IsYours"));
        Assert.Equal([imageId], GetProperty<Guid[]>(payload, "Images"));
        Assert.Same(price, GetProperty<BuyerPrice>(payload, "Price"));
        IEnumerable<object> breadcrumbs = GetProperty<IEnumerable<object>>(payload, "Breadcrumbs");
        Assert.Equal(["Produce", "Roots"], breadcrumbs.Select(b => GetProperty<string>(b, "Name")));
    }

    private static T GetProperty<T>(object instance, string name) =>
        (T)instance.GetType().GetProperty(name)!.GetValue(instance)!;

    private static async Task<IResult> InvokeGetAsync(
        Guid id, int? quantity, HttpContext context, CatalogueDbContext db, IMemberDirectory members)
    {
        MethodInfo method = typeof(ProductDetails).GetMethod("GetAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Type servicesType = typeof(ProductDetails).GetNestedType("DetailsServices", BindingFlags.NonPublic)!;
        StubCommerceDirectory commerce = new();
        BuyerSellers sellers = new(commerce, new StubBuyerAccounts());
        object services = Activator.CreateInstance(servicesType, context, db, commerce, sellers, new StubRatings(), members, new FakeTimeProvider())!;
        object?[] args = [id, quantity, services, CancellationToken.None];
        return await (Task<IResult>)method.Invoke(null, args)!;
    }

    private static async Task<IResult> InvokeGetSellerAsync(
        Guid id, CommerceRole role, HttpContext context, CatalogueDbContext db, IMemberDirectory members)
    {
        MethodInfo method = typeof(ProductDetails).GetMethod("GetSellerAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        BuyerSellers sellers = new(new StubCommerceDirectory(), new StubBuyerAccounts());
        object?[] args = [id, role, context, db, sellers, new StubRatings(), members, CancellationToken.None];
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
