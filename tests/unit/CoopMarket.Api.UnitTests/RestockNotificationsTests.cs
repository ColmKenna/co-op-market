using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoopMarket.Api.Modules;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class RestockNotificationsTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly Type EndpointHost = typeof(RestockEndpoints);
    private static readonly DateTimeOffset Now = new(2026, 7, 15, 10, 30, 0, TimeSpan.Zero);
    private static readonly Guid MemberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondMemberId = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid BusinessId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SecondBusinessId = Guid.Parse("22222222-2222-2222-2222-222222222223");
    private static readonly Guid CategoryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ProductId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid SecondProductId = Guid.Parse("44444444-4444-4444-4444-444444444445");

    // ------------------------------------------------------------------
    // QueueReadyAsync characterization tests
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_ReturnEarlyWithoutSaving_When_NoReadyRestockRequestsExist()
    {
        StubRestockDatabase store = new();
        StubCommerceDirectory commerce = new([]);
        StubBuyerAccounts accounts = new();
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, commerce, accounts);

        await sut.QueueReadyAsync(null, CancellationToken.None);

        Assert.Equal(0, commerce.VisibleSellersCalls);
        Assert.Equal(0, accounts.FindBlockedCalls);
        Assert.Equal(0, store.SaveAttempts);
        Assert.Empty(store.SavedAddedEntities);
        Assert.Empty(store.SavedDeletedEntities);
    }

    [Fact]
    public async Task Should_FilterByCommerceRoleVisibility_When_QueueReadyAsyncRuns()
    {
        Product wholesaleProduct = CreateProduct(
            id: ProductId,
            businessId: BusinessId,
            sellerRole: CommerceRole.Wholesaler,
            name: "Wholesale Apples",
            available: 5,
            reserved: 0);
        Product retailProduct = CreateProduct(
            id: SecondProductId,
            businessId: BusinessId,
            sellerRole: CommerceRole.Retailer,
            name: "Retail Apples",
            available: 5,
            reserved: 0);
        RestockRequest wholesaleRequest = CreateRequest(wholesaleProduct, MemberId, Now.AddMinutes(-10));
        RestockRequest retailRequest = CreateRequest(retailProduct, SecondMemberId, Now.AddMinutes(-5));

        List<VisibleSeller> visibleSellers = [CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")];
        StubRestockDatabase store = new()
        {
            RestockRequests = [wholesaleRequest, retailRequest],
            VisibleSellers = visibleSellers
        };
        StubCommerceDirectory commerce = new(visibleSellers);
        StubBuyerAccounts accounts = new();
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, commerce, accounts);

        await sut.QueueReadyAsync(null, CancellationToken.None);

        Assert.Equal(1, commerce.VisibleSellersCalls);
        Assert.Contains(store.ExecutedQueries, sql => sql.Contains("[p].[SellerRole]", StringComparison.OrdinalIgnoreCase));
        RestockRequest deleted = Assert.IsType<RestockRequest>(Assert.Single(store.SavedDeletedEntities));
        Assert.Equal(wholesaleRequest.Id, deleted.Id);
        OutgoingAlert alert = Assert.IsType<OutgoingAlert>(Assert.Single(store.SavedAddedEntities));
        Assert.Equal(wholesaleRequest.Id, alert.AlertId);
        Assert.Equal(MemberId, alert.MemberId);
        Assert.Equal(AlertKind.BackInStock, alert.Kind);
        Assert.Equal(ProductId, alert.SubjectId);
        Assert.Equal("Wholesale Apples", alert.Title);
        Assert.Equal(Now, alert.CreatedAtUtc);
    }

    [Fact]
    public async Task Should_StageNothing_When_NoVisibleSellersMatchReadyRequests()
    {
        Product product = CreateProduct(available: 10, reserved: 0);
        RestockRequest request = CreateRequest(product, MemberId, Now.AddMinutes(-5));
        StubRestockDatabase store = new()
        {
            RestockRequests = [request],
            VisibleSellers = []
        };
        StubCommerceDirectory commerce = new([]);
        StubBuyerAccounts accounts = new();
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, commerce, accounts);

        await sut.QueueReadyAsync(null, CancellationToken.None);

        Assert.Equal(1, commerce.VisibleSellersCalls);
        Assert.Equal(0, accounts.FindBlockedCalls);
        Assert.Equal(0, store.SaveAttempts);
        Assert.Empty(store.SavedDeletedEntities);
        Assert.Empty(store.SavedAddedEntities);
    }

    [Fact]
    public async Task Should_FilterByProductId_When_QueueReadyAsyncReceivesProductId()
    {
        Product target = CreateProduct(id: ProductId, name: "Target Carrots", available: 4, reserved: 0);
        Product other = CreateProduct(id: SecondProductId, name: "Other Carrots", available: 4, reserved: 0);
        RestockRequest targetRequest = CreateRequest(target, MemberId, Now.AddMinutes(-10));
        RestockRequest otherRequest = CreateRequest(other, SecondMemberId, Now.AddMinutes(-5));

        List<VisibleSeller> visibleSellers = [CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")];
        StubRestockDatabase store = new()
        {
            RestockRequests = [targetRequest, otherRequest],
            VisibleSellers = visibleSellers
        };
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, new StubCommerceDirectory(visibleSellers), new StubBuyerAccounts());

        await sut.QueueReadyAsync(ProductId, CancellationToken.None);

        RestockRequest deleted = Assert.IsType<RestockRequest>(Assert.Single(store.SavedDeletedEntities));
        Assert.Equal(targetRequest.Id, deleted.Id);
        OutgoingAlert alert = Assert.IsType<OutgoingAlert>(Assert.Single(store.SavedAddedEntities));
        Assert.Equal(ProductId, alert.SubjectId);
    }

    [Fact]
    public async Task Should_RemoveBlockedBuyerRequestWithoutAlert_When_SellerBlockedBuyer()
    {
        Product product = CreateProduct(available: 5, reserved: 0, name: "Fresh Honey");
        RestockRequest blockedRequest = CreateRequest(product, MemberId, Now.AddMinutes(-10));
        RestockRequest allowedRequest = CreateRequest(product, SecondMemberId, Now.AddMinutes(-5));
        List<VisibleSeller> visibleSellers = [CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")];
        StubRestockDatabase store = new()
        {
            RestockRequests = [blockedRequest, allowedRequest],
            VisibleSellers = visibleSellers
        };
        StubBuyerAccounts accounts = new(blockedPairs: [(BusinessId, MemberId)]);
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, new StubCommerceDirectory(visibleSellers), accounts);

        await sut.QueueReadyAsync(null, CancellationToken.None);

        Assert.Equal(2, store.SavedDeletedEntities.Count);
        OutgoingAlert alert = Assert.IsType<OutgoingAlert>(Assert.Single(store.SavedAddedEntities));
        Assert.Equal(allowedRequest.Id, alert.AlertId);
        Assert.Equal(SecondMemberId, alert.MemberId);
        Assert.Equal("Fresh Honey", alert.Title);
    }

    [Fact]
    public async Task Should_CapBatchAt200InDeterministicOrder_When_MoreThan200RequestsAreReady()
    {
        Product product = CreateProduct(available: 500, reserved: 0, name: "Oats");
        List<RestockRequest> requests = [];
        for (int index = 0; index < 205; index++)
            requests.Add(new RestockRequest
            {
                Id = Guid.NewGuid(),
                MemberId = Guid.NewGuid(),
                ProductId = product.Id,
                Product = product,
                RequestedAtUtc = Now.AddMinutes(-300 + index)
            });

        List<VisibleSeller> visibleSellers = [CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")];
        StubRestockDatabase store = new()
        {
            RestockRequests = requests,
            VisibleSellers = visibleSellers
        };
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, new StubCommerceDirectory(visibleSellers), new StubBuyerAccounts());

        await sut.QueueReadyAsync(null, CancellationToken.None);

        Assert.Equal(200, store.SavedDeletedEntities.Count);
        Assert.Equal(200, store.SavedAddedEntities.Count);
        Assert.Contains(store.ExecutedQueries, sql =>
            sql.Contains("ORDER BY [r].[RequestedAtUtc], [r].[Id]", StringComparison.OrdinalIgnoreCase));
        HashSet<Guid> expectedIds = [.. requests.OrderBy(r => r.RequestedAtUtc).ThenBy(r => r.Id).Take(200).Select(r => r.Id)];
        HashSet<Guid> actualIds = [.. store.SavedDeletedEntities.Cast<RestockRequest>().Select(r => r.Id)];
        Assert.Equal(expectedIds, actualIds);
    }

    [Fact]
    public async Task Should_ClearChangeTrackerAndLogWarning_When_SaveFailsWithoutCancellation()
    {
        Product product = CreateProduct(available: 5, reserved: 0);
        RestockRequest request = CreateRequest(product, MemberId, Now.AddMinutes(-5));
        List<VisibleSeller> visibleSellers = [CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")];
        StubRestockDatabase store = new()
        {
            RestockRequests = [request],
            VisibleSellers = visibleSellers,
            SaveResults = new Queue<Exception?>([new InvalidOperationException("Transient DB failure")])
        };
        RecordingLogger<RestockNotifications> logger = new();
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, new StubCommerceDirectory(visibleSellers), new StubBuyerAccounts(), logger);

        await sut.QueueReadyAsync(null, CancellationToken.None);

        Assert.Equal(1, store.SaveAttempts);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Should_PropagateCancellationWithoutClearingChangeTracker_When_TokenIsCanceled()
    {
        Product product = CreateProduct(available: 5, reserved: 0);
        RestockRequest request = CreateRequest(product, MemberId, Now.AddMinutes(-5));
        List<VisibleSeller> visibleSellers = [CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")];
        using CancellationTokenSource cts = new();
        StubRestockDatabase store = new()
        {
            RestockRequests = [request],
            VisibleSellers = visibleSellers,
            OnSaving = _ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
        };
        RecordingLogger<RestockNotifications> logger = new();
        await using CatalogueDbContext db = store.CreateContext();
        RestockNotifications sut = CreateService(db, new StubCommerceDirectory(visibleSellers), new StubBuyerAccounts(), logger);

        await Assert.ThrowsAsync<OperationCanceledException>(() => sut.QueueReadyAsync(null, cts.Token));

        Assert.NotEmpty(db.ChangeTracker.Entries());
        Assert.Empty(logger.Entries);
    }

    // ------------------------------------------------------------------
    // SubscribeAsync characterization tests
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_ReturnForbid_When_SubscribeCalledWithoutSignedInMember()
    {
        StubRestockDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeSubscribeAsync(
            ProductId,
            db,
            members: new StubMemberDirectory(null),
            sellers: CreateBuyerSellers([]));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_SubscribeProductDoesNotExist()
    {
        StubRestockDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeSubscribeAsync(
            ProductId,
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")]));

        Assert.IsType<NotFound>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_SubscribeSellerIsHiddenOrWrongRole()
    {
        Product product = CreateProduct(sellerRole: CommerceRole.Wholesaler, available: 0, reserved: 0);
        StubRestockDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeSubscribeAsync(
            ProductId,
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Retailer, "Valley Farm")]));

        Assert.IsType<NotFound>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnConflict_When_SubscribeProductIsInStock()
    {
        Product product = CreateProduct(available: 5, reserved: 2);
        StubRestockDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeSubscribeAsync(
            ProductId,
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")]));

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_SaveRequestAndReturnNoContent_When_SubscribeProductIsOutOfStock()
    {
        Product product = CreateProduct(available: 3, reserved: 3);
        StubRestockDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeSubscribeAsync(
            ProductId,
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")]));

        Assert.IsType<NoContent>(result);
        Assert.Equal(1, store.SaveAttempts);
        RestockRequest saved = Assert.IsType<RestockRequest>(Assert.Single(store.SavedAddedEntities));
        Assert.Equal(MemberId, saved.MemberId);
        Assert.Equal(ProductId, saved.ProductId);
        Assert.Equal(Now, saved.RequestedAtUtc);
    }

    [Fact]
    public async Task Should_ReturnNoContent_When_SubscribeHitsDuplicateIndexKey()
    {
        Product product = CreateProduct(available: 0, reserved: 0);
        StubRestockDatabase store = new()
        {
            Products = [product],
            SaveResults = new Queue<Exception?>([
                new DbUpdateException("Duplicate restock request", CreateSqlException(SqlErrorChecks.DuplicateIndexKey))
            ])
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeSubscribeAsync(
            ProductId,
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")]));

        Assert.IsType<NoContent>(result);
        Assert.Equal(1, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_RethrowDbUpdateException_When_SubscribeHitsNonDuplicateSqlError()
    {
        Product product = CreateProduct(available: 0, reserved: 0);
        StubRestockDatabase store = new()
        {
            Products = [product],
            SaveResults = new Queue<Exception?>([
                new DbUpdateException("Constraint failure", CreateSqlException(547))
            ])
        };
        await using CatalogueDbContext db = store.CreateContext();

        await Assert.ThrowsAsync<DbUpdateException>(() => InvokeSubscribeAsync(
            ProductId,
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")])));
    }

    // ------------------------------------------------------------------
    // CancelAsync characterization tests
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_ReturnForbid_When_CancelCalledWithoutSignedInMember()
    {
        StubRestockDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCancelAsync(ProductId, db, members: new StubMemberDirectory(null));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Empty(store.ExecutedNonQueries);
    }

    [Fact]
    public async Task Should_DeleteMatchingRequestAndReturnNoContent_When_CancelCalledByMember()
    {
        StubRestockDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCancelAsync(ProductId, db);

        Assert.IsType<NoContent>(result);
        string deleteSql = Assert.Single(store.ExecutedNonQueries);
        Assert.Contains("DELETE", deleteSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[catalogue].[RestockRequests]", deleteSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(ProductId, store.LastNonQueryParameters);
        Assert.Contains(MemberId, store.LastNonQueryParameters);
    }

    // ------------------------------------------------------------------
    // ListAsync characterization tests
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_ReturnForbid_When_ListCalledWithoutSignedInMember()
    {
        StubRestockDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeListAsync(db, members: new StubMemberDirectory(null), sellers: CreateBuyerSellers([]));

        Assert.IsType<ForbidHttpResult>(result);
    }

    [Fact]
    public async Task Should_HideNameForPausedOrHiddenSellerProducts_When_ListCalled()
    {
        Product visibleActive = CreateProduct(
            id: ProductId,
            businessId: BusinessId,
            sellerRole: CommerceRole.Wholesaler,
            name: "Visible Cheese",
            state: ProductState.Active,
            available: 0,
            reserved: 0);
        Product pausedProduct = CreateProduct(
            id: SecondProductId,
            businessId: BusinessId,
            sellerRole: CommerceRole.Wholesaler,
            name: "Paused Cheese",
            state: ProductState.Paused,
            available: 0,
            reserved: 0);
        Guid hiddenProductId = Guid.Parse("44444444-4444-4444-4444-444444444446");
        Product hiddenSellerProduct = CreateProduct(
            id: hiddenProductId,
            businessId: SecondBusinessId,
            sellerRole: CommerceRole.Retailer,
            name: "Hidden Seller Honey",
            state: ProductState.Active,
            available: 0,
            reserved: 0);

        StubRestockDatabase store = new()
        {
            RestockRequests =
            [
                CreateRequest(visibleActive, MemberId, Now.AddMinutes(-30)),
                CreateRequest(pausedProduct, MemberId, Now.AddMinutes(-10)),
                CreateRequest(hiddenSellerProduct, MemberId, Now.AddMinutes(-20))
            ]
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeListAsync(
            db,
            sellers: CreateBuyerSellers([CreateSeller(BusinessId, CommerceRole.Wholesaler, "Valley Farm")]));

        IStatusCodeHttpResult status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, status.StatusCode);
        IValueHttpResult payload = Assert.IsAssignableFrom<IValueHttpResult>(result);
        JsonElement items = JsonSerializer.SerializeToElement(payload.Value);
        Assert.Equal(3, items.GetArrayLength());

        // Ordered by RequestedAtUtc descending: paused (-10), hidden (-20), visible (-30).
        Assert.Equal(SecondProductId, items[0].GetProperty("ProductId").GetGuid());
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("Name").ValueKind);

        Assert.Equal(hiddenProductId, items[1].GetProperty("ProductId").GetGuid());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("Name").ValueKind);

        Assert.Equal(ProductId, items[2].GetProperty("ProductId").GetGuid());
        Assert.Equal("Visible Cheese", items[2].GetProperty("Name").GetString());
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static RestockNotifications CreateService(
        CatalogueDbContext db,
        ICommerceDirectory commerce,
        IBuyerAccounts accounts,
        ILogger<RestockNotifications>? logger = null) =>
        new(db, commerce, accounts, new FakeTimeProvider(Now), logger ?? NullLogger<RestockNotifications>.Instance);

    private static BuyerSellers CreateBuyerSellers(List<VisibleSeller> visible, HashSet<Guid>? blocking = null) =>
        new(new StubCommerceDirectory(visible), new StubBuyerAccounts(blockingSellers: blocking));

    private static Task<IResult> InvokeSubscribeAsync(
        Guid id,
        CatalogueDbContext db,
        StubMemberDirectory? members = null,
        BuyerSellers? sellers = null)
    {
        MethodInfo method = EndpointHost.GetMethod("SubscribeAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args =
        [
            id,
            CreateHttpContext(),
            members ?? new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            db,
            sellers ?? CreateBuyerSellers([]),
            new FakeTimeProvider(Now),
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokeCancelAsync(
        Guid id,
        CatalogueDbContext db,
        StubMemberDirectory? members = null)
    {
        MethodInfo method = EndpointHost.GetMethod("CancelAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args =
        [
            id,
            CreateHttpContext(),
            members ?? new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            db,
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokeListAsync(
        CatalogueDbContext db,
        StubMemberDirectory? members = null,
        BuyerSellers? sellers = null)
    {
        MethodInfo method = EndpointHost.GetMethod("ListAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args =
        [
            CreateHttpContext(),
            members ?? new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            db,
            sellers ?? CreateBuyerSellers([]),
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static DefaultHttpContext CreateHttpContext() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice-account")], "Test"))
    };

    private static VisibleSeller CreateSeller(Guid id, CommerceRole role, string name) =>
        new(id, role, name, "hello@example.ie", false, "IE1234567T", "1 Main St", null, "Cork", null, Now.AddDays(-30), null);

    private static Product CreateProduct(
        Guid? id = null,
        Guid? businessId = null,
        CommerceRole sellerRole = CommerceRole.Wholesaler,
        string name = "Carrots",
        ProductState state = ProductState.Active,
        decimal? unitPrice = 10m,
        int available = 5,
        int reserved = 0,
        bool hasImage = true)
    {
        Guid productId = id ?? ProductId;
        Product product = new()
        {
            Id = productId,
            BusinessId = businessId ?? BusinessId,
            SellerRole = sellerRole,
            Name = name,
            Description = "Fresh produce",
            Sku = $"SKU-{productId:N}"[..16],
            Unit = "box",
            MinimumOrderQuantity = 1,
            CategoryId = CategoryId,
            State = state,
            UnitPrice = unitPrice,
            Available = available,
            Reserved = reserved,
            CreatedAtUtc = Now.AddDays(-1)
        };
        if (hasImage)
            product.Images.Add(new ProductImage { Id = Guid.NewGuid(), ProductId = productId, Position = 0, Content = [1, 2, 3] });
        return product;
    }

    private static RestockRequest CreateRequest(Product product, Guid memberId, DateTimeOffset requestedAtUtc) => new()
    {
        Id = Guid.NewGuid(),
        MemberId = memberId,
        ProductId = product.Id,
        Product = product,
        RequestedAtUtc = requestedAtUtc
    };

    private static SqlException CreateSqlException(int errorNumber)
    {
        ConstructorInfo sqlErrorCtor = typeof(SqlError)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .OrderBy(ctor => ctor.GetParameters().Length)
            .First(ctor => ctor.GetParameters() is [{ ParameterType: var first }, ..] && first == typeof(int));

        ParameterInfo[] parameters = sqlErrorCtor.GetParameters();
        object?[] args = new object?[parameters.Length];
        args[0] = errorNumber;
        for (int index = 1; index < parameters.Length; index++)
        {
            Type parameterType = parameters[index].ParameterType;
            args[index] = parameterType == typeof(string)
                ? string.Empty
                : parameterType.IsValueType
                    ? Activator.CreateInstance(parameterType)
                    : null;
        }

        SqlError sqlError = (SqlError)sqlErrorCtor.Invoke(args);
        SqlErrorCollection errorCollection = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        MethodInfo addMethod = typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic)!;
        addMethod.Invoke(errorCollection, [sqlError]);

        MethodInfo createException = typeof(SqlException).GetMethod(
            "CreateException",
            BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(SqlErrorCollection), typeof(string)])!;
        return (SqlException)createException.Invoke(null, [errorCollection, "16.0.0"])!;
    }

    // ------------------------------------------------------------------
    // Lightweight in-memory stubs
    // ------------------------------------------------------------------

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }

    private sealed class StubMemberDirectory(MemberSummary? signedIn) : IMemberDirectory
    {
        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(signedIn?.Id == id ? signedIn : null);

        public Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult(signedIn);
    }

    private sealed class StubCommerceDirectory(List<VisibleSeller> visible) : ICommerceDirectory
    {
        public int VisibleSellersCalls { get; private set; }

        public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token)
        {
            VisibleSellersCalls++;
            HashSet<Guid> requested = [.. businessIds];
            return Task.FromResult<List<VisibleSeller>>([.. visible.Where(s => requested.Contains(s.Id))]);
        }

        public Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) =>
            throw new NotImplementedException();

        public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) =>
            throw new NotImplementedException();

        public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) =>
            throw new NotImplementedException();

        public Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token) =>
            throw new NotImplementedException();

        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class StubBuyerAccounts(
        HashSet<(Guid BusinessId, Guid BuyerId)>? blockedPairs = null,
        HashSet<Guid>? blockingSellers = null) : IBuyerAccounts
    {
        public int FindBlockedCalls { get; private set; }

        public Task<HashSet<(Guid BusinessId, Guid BuyerId)>> FindBlockedAsync(
            Guid[] businessIds, Guid[] buyerIds, CancellationToken token)
        {
            FindBlockedCalls++;
            HashSet<Guid> businesses = [.. businessIds];
            HashSet<Guid> buyers = [.. buyerIds];
            HashSet<(Guid, Guid)> matching = blockedPairs is null
                ? []
                : [.. blockedPairs.Where(pair => businesses.Contains(pair.BusinessId) && buyers.Contains(pair.BuyerId))];
            return Task.FromResult(matching);
        }

        public Task<HashSet<Guid>> FindSellersBlockingAsync(Guid buyerId, CancellationToken token) =>
            Task.FromResult(blockingSellers ?? []);
    }

    private sealed class StubRestockDatabase
    {
        private static readonly Regex SelectColumnPattern = new(@"\[(?<alias>\w+)\]\.\[(?<col>\w+)\]", RegexOptions.Compiled);
        private static readonly Regex ProductIdParamPattern = new(@"\[r\]\.\[ProductId\]\s*=\s*(?<param>@\w+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex MemberIdParamPattern = new(@"\[r\]\.\[MemberId\]\s*=\s*(?<param>@\w+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex TopPattern = new(@"TOP\((?:(?<num>\d+)|(?<param>@\w+))\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public List<Product> Products { get; init; } = [];
        public List<RestockRequest> RestockRequests { get; init; } = [];
        public List<VisibleSeller> VisibleSellers { get; init; } = [];
        public Queue<Exception?> SaveResults { get; init; } = new();
        public Action<CancellationToken>? OnSaving { get; init; }
        public int SaveAttempts { get; private set; }
        public List<object> SavedAddedEntities { get; } = [];
        public List<object> SavedDeletedEntities { get; } = [];
        public List<string> ExecutedQueries { get; } = [];
        public List<string> ExecutedNonQueries { get; } = [];
        public List<object?> LastNonQueryParameters { get; } = [];

        public CatalogueDbContext CreateContext()
        {
            DbContextOptions<CatalogueDbContext> options = new DbContextOptionsBuilder<CatalogueDbContext>()
                .UseSqlServer(UnusedSqlServer)
                .AddInterceptors(
                    new SuppressConnectionInterceptor(),
                    new QueryInterceptor(this),
                    new SaveInterceptor(this))
                .Options;
            return new CatalogueDbContext(options);
        }

        private DbDataReader ExecuteQuery(DbCommand command)
        {
            string sql = command.CommandText;
            ExecutedQueries.Add(sql);

            if (sql.Contains("FROM [catalogue].[Products]", StringComparison.OrdinalIgnoreCase))
            {
                Guid? idFilter = command.Parameters.Cast<DbParameter>()
                    .Select(p => p.Value)
                    .OfType<Guid>()
                    .Cast<Guid?>()
                    .FirstOrDefault();
                List<Product> matching = [.. Products.Where(p =>
                    p.State == ProductState.Active &&
                    p.UnitPrice is not null &&
                    p.Images.Count > 0 &&
                    (idFilter is null || p.Id == idFilter.Value))];
                return BuildEntityReader(sql, matching, GetProductColumn);
            }

            if (sql.Contains("FROM [catalogue].[RestockRequests]", StringComparison.OrdinalIgnoreCase))
                return ExecuteRestockQuery(command, sql);

            throw new NotSupportedException($"Unhandled SQL in test stub: {sql}");
        }

        private DbDataReader ExecuteRestockQuery(DbCommand command, string sql)
        {
            if (sql.Contains("SELECT DISTINCT", StringComparison.OrdinalIgnoreCase))
            {
                IEnumerable<RestockRequest> ready = FilterReadyRequests(command, sql);
                Guid[] ids = [.. ready.Select(r => r.Product.BusinessId).Distinct()];
                DataTable table = new();
                table.Columns.Add("c0", typeof(Guid));
                foreach (Guid id in ids)
                    table.Rows.Add(id);
                return table.CreateDataReader();
            }

            if (sql.Contains("ORDER BY [r].[RequestedAtUtc] DESC", StringComparison.OrdinalIgnoreCase))
            {
                IEnumerable<RestockRequest> mine = RestockRequests;
                if (TryGetGuidParameter(command, sql, MemberIdParamPattern) is { } memberId)
                    mine = mine.Where(r => r.MemberId == memberId);
                mine = mine.OrderByDescending(r => r.RequestedAtUtc);
                return BuildEntityReader(sql, [.. mine], GetRestockRowColumn);
            }

            IEnumerable<RestockRequest> batch = FilterReadyRequests(command, sql);
            HashSet<(Guid Id, CommerceRole Role)> visibleSet = [.. VisibleSellers.Select(s => (s.Id, s.Role))];
            batch = batch.Where(r => visibleSet.Contains((r.Product.BusinessId, r.Product.SellerRole)))
                .OrderBy(r => r.RequestedAtUtc).ThenBy(r => r.Id);
            if (TryGetTopLimit(command, sql) is { } limit)
                batch = batch.Take(limit);
            return BuildEntityReader(sql, [.. batch], GetRestockRowColumn);
        }

        private IEnumerable<RestockRequest> FilterReadyRequests(DbCommand command, string sql)
        {
            IEnumerable<RestockRequest> ready = RestockRequests.Where(r =>
                r.Product.State == ProductState.Active &&
                r.Product.Available > r.Product.Reserved &&
                r.Product.UnitPrice is not null &&
                r.Product.Images.Count > 0);
            if (TryGetGuidParameter(command, sql, ProductIdParamPattern) is { } productId)
                ready = ready.Where(r => r.ProductId == productId);
            return ready;
        }

        private static Guid? TryGetGuidParameter(DbCommand command, string sql, Regex pattern)
        {
            Match match = pattern.Match(sql);
            if (!match.Success)
                return null;
            string paramName = match.Groups["param"].Value;
            DbParameter? param = command.Parameters.Cast<DbParameter>()
                .FirstOrDefault(p => string.Equals(p.ParameterName, paramName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals($"@{p.ParameterName}", paramName, StringComparison.OrdinalIgnoreCase));
            return param?.Value is Guid id ? id : null;
        }

        private static int? TryGetTopLimit(DbCommand command, string sql)
        {
            Match match = TopPattern.Match(sql);
            if (!match.Success)
                return null;
            if (match.Groups["num"].Success && int.TryParse(match.Groups["num"].Value, out int literal))
                return literal;
            string paramName = match.Groups["param"].Value;
            DbParameter? param = command.Parameters.Cast<DbParameter>()
                .FirstOrDefault(p => string.Equals(p.ParameterName, paramName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals($"@{p.ParameterName}", paramName, StringComparison.OrdinalIgnoreCase));
            return param?.Value is int value ? value : null;
        }

        private static List<(string Alias, string Column)> ParseSelectColumns(string sql)
        {
            int selectIndex = sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);
            Match fromMatch = Regex.Match(sql[selectIndex..], @"\sFROM\s", RegexOptions.IgnoreCase);
            string selectClause = sql.Substring(selectIndex, fromMatch.Index);
            return [.. SelectColumnPattern.Matches(selectClause)
                .Select(m => (m.Groups["alias"].Value, m.Groups["col"].Value))];
        }

        private static DbDataReader BuildEntityReader<T>(
            string sql,
            IReadOnlyList<T> items,
            Func<T, string, (Type Type, object? Value)> selector)
        {
            List<(string Alias, string Column)> columns = ParseSelectColumns(sql);
            DataTable table = new();
            for (int index = 0; index < columns.Count; index++)
            {
                Type colType = items.Count > 0
                    ? selector(items[0], columns[index].Column).Type
                    : typeof(object);
                table.Columns.Add($"c{index}", colType);
            }

            foreach (T item in items)
            {
                object[] values = new object[columns.Count];
                for (int index = 0; index < columns.Count; index++)
                    values[index] = selector(item, columns[index].Column).Value ?? DBNull.Value;
                table.Rows.Add(values);
            }

            return table.CreateDataReader();
        }

        private static (Type Type, object? Value) GetProductColumn(Product p, string col) => col switch
        {
            "Id" => (typeof(Guid), p.Id),
            "BusinessId" => (typeof(Guid), p.BusinessId),
            "SellerRole" => (typeof(int), (int)p.SellerRole),
            "Name" => (typeof(string), p.Name),
            "State" => (typeof(int), (int)p.State),
            "Available" => (typeof(int), p.Available),
            "Reserved" => (typeof(int), p.Reserved),
            _ => throw new NotSupportedException($"Unknown Product column: {col}")
        };

        private static (Type Type, object? Value) GetRestockRowColumn(RestockRequest r, string col) => col switch
        {
            "Id" => (typeof(Guid), r.Id),
            "MemberId" => (typeof(Guid), r.MemberId),
            "ProductId" => (typeof(Guid), r.ProductId),
            "RequestedAtUtc" => (typeof(DateTimeOffset), r.RequestedAtUtc),
            "Name" => (typeof(string), r.Product.Name),
            "State" => (typeof(int), (int)r.Product.State),
            "BusinessId" => (typeof(Guid), r.Product.BusinessId),
            "SellerRole" => (typeof(int), (int)r.Product.SellerRole),
            _ => throw new NotSupportedException($"Unknown RestockRequest column: {col}")
        };

        private sealed class SuppressConnectionInterceptor : DbConnectionInterceptor
        {
            public override InterceptionResult ConnectionOpening(
                DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
                InterceptionResult.Suppress();

            public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
                DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
                CancellationToken cancellationToken = default) =>
                ValueTask.FromResult(InterceptionResult.Suppress());

            public override InterceptionResult ConnectionClosing(
                DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
                InterceptionResult.Suppress();

            public override ValueTask<InterceptionResult> ConnectionClosingAsync(
                DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
                CancellationToken cancellationToken = default) =>
                ValueTask.FromResult(InterceptionResult.Suppress());
        }

        private sealed class QueryInterceptor(StubRestockDatabase store) : DbCommandInterceptor
        {
            public override InterceptionResult<DbDataReader> ReaderExecuting(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
                InterceptionResult<DbDataReader>.SuppressWithResult(store.ExecuteQuery(command));

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(store.ExecuteQuery(command)));
            }

            public override InterceptionResult<int> NonQueryExecuting(
                DbCommand command, CommandEventData eventData, InterceptionResult<int> result) =>
                InterceptionResult<int>.SuppressWithResult(RecordNonQuery(command));

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(RecordNonQuery(command)));
            }

            private int RecordNonQuery(DbCommand command)
            {
                store.ExecutedNonQueries.Add(command.CommandText);
                store.LastNonQueryParameters.Clear();
                store.LastNonQueryParameters.AddRange(command.Parameters.Cast<DbParameter>().Select(p => p.Value));
                return 1;
            }
        }

        private sealed class SaveInterceptor(StubRestockDatabase store) : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                store.SaveAttempts++;
                store.OnSaving?.Invoke(cancellationToken);
                if (store.SaveResults.Count > 0 && store.SaveResults.Dequeue() is { } error)
                    throw error;
                cancellationToken.ThrowIfCancellationRequested();
                if (eventData.Context is { } context)
                {
                    foreach (var entry in context.ChangeTracker.Entries())
                    {
                        if (entry.State == EntityState.Added)
                            store.SavedAddedEntities.Add(entry.Entity);
                        else if (entry.State == EntityState.Deleted)
                            store.SavedDeletedEntities.Add(entry.Entity);
                    }
                }
                return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(1));
            }
        }
    }
}
