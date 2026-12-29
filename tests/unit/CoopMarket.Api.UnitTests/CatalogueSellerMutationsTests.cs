using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Security.Claims;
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
using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class CatalogueSellerMutationsTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly DateTimeOffset Now = new(2026, 7, 15, 10, 30, 0, TimeSpan.Zero);
    private static readonly Guid MemberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BusinessId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CategoryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ProductId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly byte[] CurrentVersionBytes = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly string CurrentVersion = Convert.ToBase64String(CurrentVersionBytes);
    private static readonly string StaleVersion = Convert.ToBase64String([9, 9, 9, 9, 9, 9, 9, 9]);

    // ------------------------------------------------------------------
    // Rowversion conflict checks across all five seller mutation handlers
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("stale")]
    public async Task Should_ReturnConflict_When_CatalogueEditVersionMismatches(string? version)
    {
        string? supplied = version == "stale" ? StaleVersion : version;
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product], Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueEditAsync(
            ProductId,
            CreateDraftRequest() with { Version = supplied },
            db);

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("stale")]
    public async Task Should_ReturnConflict_When_ProductUploadVersionMismatches(string? version)
    {
        string? supplied = version == "stale" ? StaleVersion : version;
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductUploadAsync(ProductId, supplied!, new FormFileCollection(), db);

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("stale")]
    public async Task Should_ReturnConflict_When_ProductChangeVersionMismatches(string? version)
    {
        string? supplied = version == "stale" ? StaleVersion : version;
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(supplied, "draft"), db);

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("stale")]
    public async Task Should_ReturnConflict_When_PriceSaveVersionMismatches(string? version)
    {
        string? supplied = version == "stale" ? StaleVersion : version;
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();
        PriceInput input = new(supplied!, 12.50m, 0m, null, null, null, null);

        IResult result = await InvokePriceSaveAsync(ProductId, input, db);

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("stale")]
    public async Task Should_ReturnConflict_When_InventoryUpdateVersionMismatches(string? version)
    {
        string? supplied = version == "stale" ? StaleVersion : version;
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();
        StockInput input = new(supplied!, 20, 5, false);

        IResult result = await InvokeInventoryUpdateAsync(ProductId, input, db);

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    // ------------------------------------------------------------------
    // CatalogueEndpoints.CreateAsync / EditAsync (SaveAsync)
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_ReturnValidationProblem_When_CatalogueCreateReceivesInvalidInput()
    {
        StubCatalogueDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();
        DraftRequest invalid = new(" ", "", null, " ", 0, null, null, false);

        IResult result = await InvokeCatalogueCreateAsync(invalid, db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Contains("name", errors.Keys);
        Assert.Contains("sku", errors.Keys);
        Assert.Contains("description", errors.Keys);
        Assert.Contains("unit", errors.Keys);
        Assert.Contains("minimumOrderQuantity", errors.Keys);
        Assert.Contains("categoryId", errors.Keys);
    }

    [Fact]
    public async Task Should_ReturnValidationProblem_When_CatalogueCreateReferencesMissingCategory()
    {
        StubCatalogueDatabase store = new() { Categories = [] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueCreateAsync(CreateDraftRequest(), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Choose an existing category."], Assert.Contains("categoryId", errors));
    }

    [Fact]
    public async Task Should_ReturnValidationProblem_When_CatalogueCreateUsesDuplicateSku()
    {
        StubCatalogueDatabase store = new()
        {
            Categories = [CreateCategory()],
            HasDuplicateSku = true
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueCreateAsync(CreateDraftRequest(), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["This SKU is already in your business catalogue."], Assert.Contains("sku", errors));
    }

    [Fact]
    public async Task Should_CreateProductWithNewCategoryAndTrimmedFields_When_CatalogueCreateSucceeds()
    {
        StubCatalogueDatabase store = new() { Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();
        DraftRequest input = new(
            "  Carrots  ", "  SKU-1  ", "  Fresh organic carrots  ", "  box  ", 3,
            CategoryId, "  Roots  ", PublishOnCompletion: true,
            Brand: "  Farm Co  ", Tags: "  veg  ", Highlights: "  Local  ", Specifications: "  5kg  ");

        IResult result = await InvokeCatalogueCreateAsync(
            input,
            db,
            business: CreateBusiness(isComplete: false));

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(1, store.SaveAttempts);
        Category addedCategory = Assert.Single(store.SavedAddedEntities.OfType<Category>());
        Assert.Equal("Roots", addedCategory.Name);
        Assert.Equal(CategoryId, addedCategory.ParentId);

        Product addedProduct = Assert.Single(store.SavedAddedEntities.OfType<Product>());
        Assert.Equal("Carrots", addedProduct.Name);
        Assert.Equal("SKU-1", addedProduct.Sku);
        Assert.Equal("Fresh organic carrots", addedProduct.Description);
        Assert.Equal("box", addedProduct.Unit);
        Assert.Equal("Farm Co", addedProduct.Brand);
        Assert.Equal("veg", addedProduct.Tags);
        Assert.Equal("Local", addedProduct.Highlights);
        Assert.Equal("5kg", addedProduct.Specifications);
        Assert.Equal(3, addedProduct.MinimumOrderQuantity);
        Assert.Equal(addedCategory.Id, addedProduct.CategoryId);
        Assert.Equal(Now, addedProduct.CreatedAtUtc);
        Assert.True(addedProduct.PublishOnCompletion);
    }

    [Fact]
    public async Task Should_ClearPublishOnCompletion_When_BusinessProfileIsAlreadyComplete()
    {
        Product product = CreateProduct(state: ProductState.Draft);
        StubCatalogueDatabase store = new() { Products = [product], Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueEditAsync(
            ProductId,
            CreateDraftRequest() with { Version = CurrentVersion, PublishOnCompletion = true },
            db,
            business: CreateBusiness(isComplete: true));

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Product tracked = Assert.Single(db.ChangeTracker.Entries<Product>()).Entity;
        Assert.False(tracked.PublishOnCompletion);
    }

    [Fact]
    public async Task Should_RetryAndClearChangeTracker_When_CatalogueSaveHitsDuplicateIndexKeyOnce()
    {
        StubCatalogueDatabase store = new()
        {
            Categories = [CreateCategory()],
            SaveResults = new Queue<Exception?>([
                new DbUpdateException("Duplicate index", CreateSqlException(SqlErrorChecks.DuplicateIndexKey)),
                null
            ])
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueCreateAsync(CreateDraftRequest(), db);

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(2, store.SaveAttempts);
        Assert.Single(db.ChangeTracker.Entries<Product>());
    }

    [Fact]
    public async Task Should_ReturnConflict_When_CatalogueEditThrowsConcurrencyException()
    {
        Product product = CreateProduct();
        StubCatalogueDatabase store = new()
        {
            Products = [product],
            Categories = [CreateCategory()],
            SaveResults = new Queue<Exception?>([new DbUpdateConcurrencyException("Concurrent edit")])
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueEditAsync(
            ProductId,
            CreateDraftRequest() with { Version = CurrentVersion },
            db);

        Assert.IsType<Conflict>(result);
    }

    [Fact]
    public async Task Should_ReturnForbid_When_CatalogueEditProductDoesNotExist()
    {
        StubCatalogueDatabase store = new() { Products = [], Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueEditAsync(
            ProductId,
            CreateDraftRequest() with { Version = CurrentVersion },
            db);

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnForbid_When_CatalogueCreateIsUnauthorized()
    {
        StubCatalogueDatabase store = new() { Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueCreateAsync(
            CreateDraftRequest(),
            db,
            members: new StubMemberDirectory(null));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_EnsureBusiness_When_SellerHasNoBusinessYet()
    {
        SellerBusiness ensured = CreateBusiness(isComplete: false);
        StubCommerceDirectory commerce = new(business: null, ensuredBusiness: ensured);
        StubCatalogueDatabase store = new() { Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeCatalogueCreateAsync(
            CreateDraftRequest(),
            db,
            commerce: commerce);

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(1, commerce.EnsureBusinessCalls);
        Product addedProduct = Assert.Single(store.SavedAddedEntities.OfType<Product>());
        Assert.Equal(ensured.Id, addedProduct.BusinessId);
    }

    [Fact]
    public async Task Should_RethrowDuplicateIndexKey_When_CatalogueSaveExceedsThreeAttempts()
    {
        StubCatalogueDatabase store = new()
        {
            Categories = [CreateCategory()],
            SaveResults = new Queue<Exception?>([
                new DbUpdateException("Duplicate index 1", CreateSqlException(SqlErrorChecks.DuplicateIndexKey)),
                new DbUpdateException("Duplicate index 2", CreateSqlException(SqlErrorChecks.DuplicateIndexKey)),
                new DbUpdateException("Duplicate index 3", CreateSqlException(SqlErrorChecks.DuplicateIndexKey))
            ])
        };
        await using CatalogueDbContext db = store.CreateContext();

        await Assert.ThrowsAsync<DbUpdateException>(() => InvokeCatalogueCreateAsync(CreateDraftRequest(), db));

        Assert.Equal(3, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnValidationProblem_When_DraftOptionalFieldsExceedLimits()
    {
        StubCatalogueDatabase store = new() { Categories = [CreateCategory()] };
        await using CatalogueDbContext db = store.CreateContext();
        DraftRequest invalid = CreateDraftRequest() with
        {
            Brand = new string('b', Product.BrandLimit + 1),
            Tags = new string('t', Product.TagsLimit + 1),
            Highlights = new string('h', Product.HighlightsLimit + 1),
            Specifications = new string('s', Product.SpecificationsLimit + 1),
            NewCategory = new string('c', Category.NameLimit + 1)
        };

        IResult result = await InvokeCatalogueCreateAsync(invalid, db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal([$"Use up to {Product.BrandLimit} characters."], Assert.Contains("brand", errors));
        Assert.Equal([$"Use up to {Product.TagsLimit} characters."], Assert.Contains("tags", errors));
        Assert.Equal([$"Use up to {Product.HighlightsLimit} characters."], Assert.Contains("highlights", errors));
        Assert.Equal([$"Use up to {Product.SpecificationsLimit} characters."], Assert.Contains("specifications", errors));
        Assert.Equal([$"Use up to {Category.NameLimit} characters."], Assert.Contains("newCategory", errors));
    }

    // ------------------------------------------------------------------
    // ProductChanges.ChangeAsync action branches
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_ReturnValidationError_When_PublishingWithIncompleteBusiness()
    {
        Product product = CreateProduct(unitPrice: 10m);
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [CreateImage(0)] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(
            ProductId,
            new ProductAction(CurrentVersion, "publish"),
            db,
            business: CreateBusiness(isComplete: false));

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Complete your business profile before publishing."], Assert.Contains("product", errors));
    }

    [Fact]
    public async Task Should_ReturnValidationError_When_PublishingWithoutImages()
    {
        Product product = CreateProduct(unitPrice: 10m);
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "publish"), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["At least one product image is required to publish."], Assert.Contains("product", errors));
    }

    [Fact]
    public async Task Should_ReturnValidationError_When_PublishingWithoutUnitPrice()
    {
        Product product = CreateProduct(unitPrice: null);
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [CreateImage(0)] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "publish"), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Set a unit price before publishing."], Assert.Contains("product", errors));
    }

    [Fact]
    public async Task Should_ReturnNoContentWithoutSaving_When_PublishingAlreadyActiveProduct()
    {
        Product product = CreateProduct(state: ProductState.Active, unitPrice: 10m);
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [CreateImage(0)] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "publish"), db);

        Assert.IsType<NoContent>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ActivateProductAndStampPublishedTime_When_PublishingReadyDraft()
    {
        Product product = CreateProduct(state: ProductState.Draft, unitPrice: 10m, publishOnCompletion: true);
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [CreateImage(0)] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "publish"), db);

        Assert.IsType<NoContent>(result);
        Product tracked = Assert.Single(db.ChangeTracker.Entries<Product>()).Entity;
        Assert.Equal(ProductState.Active, tracked.State);
        Assert.Equal(Now, tracked.PublishedAtUtc);
        Assert.False(tracked.PublishOnCompletion);
        Assert.Equal(1, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnValidationError_When_PausingNonActiveProduct()
    {
        Product product = CreateProduct(state: ProductState.Draft);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "pause"), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Only an active product can be paused."], Assert.Contains("product", errors));
    }

    [Fact]
    public async Task Should_PauseActiveProduct_When_ActionIsPause()
    {
        Product product = CreateProduct(state: ProductState.Active, publishOnCompletion: true);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "pause"), db);

        Assert.IsType<NoContent>(result);
        Product tracked = Assert.Single(db.ChangeTracker.Entries<Product>()).Entity;
        Assert.Equal(ProductState.Paused, tracked.State);
        Assert.False(tracked.PublishOnCompletion);
    }

    [Fact]
    public async Task Should_MoveProductToDraft_When_ActionIsDraft()
    {
        Product product = CreateProduct(state: ProductState.Active, publishOnCompletion: true);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "draft"), db);

        Assert.IsType<NoContent>(result);
        Product tracked = Assert.Single(db.ChangeTracker.Entries<Product>()).Entity;
        Assert.Equal(ProductState.Draft, tracked.State);
        Assert.False(tracked.PublishOnCompletion);
    }

    [Fact]
    public async Task Should_RequireConfirmation_When_DeletingProduct()
    {
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "delete", Confirm: false), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Confirm permanent deletion first."], Assert.Contains("product", errors));
    }

    [Fact]
    public async Task Should_MarkProductDeleted_When_DeleteIsConfirmed()
    {
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "delete", Confirm: true), db);

        Assert.IsType<NoContent>(result);
        Product deleted = Assert.Single(store.SavedDeletedEntities.OfType<Product>());
        Assert.Equal(ProductId, deleted.Id);
    }

    [Fact]
    public async Task Should_ReturnValidationError_When_ImageActionMovesPastBounds()
    {
        ProductImage first = CreateImage(0);
        ProductImage second = CreateImage(1);
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [first, second] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult earlierResult = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "earlier", first.Id), db);
        IResult laterResult = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "later", second.Id), db);

        Assert.Equal(["The image is already at that end."], Assert.Contains("product", AssertValidationProblem(earlierResult)));
        Assert.Equal(["The image is already at that end."], Assert.Contains("product", AssertValidationProblem(laterResult)));
    }

    [Fact]
    public async Task Should_ReorderImages_When_ActionIsEarlier()
    {
        ProductImage first = CreateImage(0);
        ProductImage second = CreateImage(1);
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [first, second] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "earlier", second.Id), db);

        Assert.IsType<NoContent>(result);
        Dictionary<Guid, int> positions = db.ChangeTracker.Entries<ProductImage>()
            .ToDictionary(e => e.Entity.Id, e => e.Entity.Position);
        Assert.Equal(0, positions[second.Id]);
        Assert.Equal(1, positions[first.Id]);
    }

    [Fact]
    public async Task Should_SwitchActiveProductToDraft_When_RemovingLastImage()
    {
        ProductImage onlyImage = CreateImage(0);
        Product product = CreateProduct(state: ProductState.Active);
        StubCatalogueDatabase store = new() { Products = [product], ProductImages = [onlyImage] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "remove", onlyImage.Id), db);

        Assert.IsType<NoContent>(result);
        Product tracked = Assert.Single(db.ChangeTracker.Entries<Product>()).Entity;
        Assert.Equal(ProductState.Draft, tracked.State);
        ProductImage deletedImage = Assert.Single(store.SavedDeletedEntities.OfType<ProductImage>());
        Assert.Equal(onlyImage.Id, deletedImage.Id);
    }

    [Fact]
    public async Task Should_ReturnValidationError_When_ProductActionIsUnknown()
    {
        Product product = CreateProduct();
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeProductChangeAsync(ProductId, new ProductAction(CurrentVersion, "unknown"), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(["Choose a product action."], Assert.Contains("product", errors));
    }

    // ------------------------------------------------------------------
    // InventoryEndpoints.UpdateAsync
    // ------------------------------------------------------------------

    [Fact]
    public async Task Should_QueueLowStockAlert_When_InventoryUpdateCrossesThreshold()
    {
        Product product = CreateProduct(available: 25, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();
        StockInput input = new(CurrentVersion, Available: 12, LowStockThreshold: 10, AutoHide: true);

        IResult result = await InvokeInventoryUpdateAsync(ProductId, input, db);

        Assert.IsType<NoContent>(result);
        Product tracked = Assert.Single(db.ChangeTracker.Entries<Product>()).Entity;
        Assert.Equal(12, tracked.Available);
        Assert.Equal(7, tracked.Sellable);
        Assert.True(tracked.AutoHide);
        Assert.Equal(Now, tracked.StockUpdatedAtUtc);
        OutgoingAlert alert = Assert.Single(store.SavedAddedEntities.OfType<OutgoingAlert>());
        Assert.Equal(MemberId, alert.MemberId);
        Assert.Equal(AlertKind.LowStock, alert.Kind);
        Assert.Equal(ProductId, alert.SubjectId);
        Assert.Equal(Now, alert.CreatedAtUtc);
    }

    [Fact]
    public async Task Should_NotQueueLowStockAlert_When_InventoryStaysAboveThreshold()
    {
        Product product = CreateProduct(available: 25, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();
        StockInput input = new(CurrentVersion, Available: 20, LowStockThreshold: 10, AutoHide: false);

        IResult result = await InvokeInventoryUpdateAsync(ProductId, input, db);

        Assert.IsType<NoContent>(result);
        Assert.Empty(db.ChangeTracker.Entries<OutgoingAlert>());
    }

    [Fact]
    public async Task Should_ReturnConflict_When_InventoryUpdateThrowsConcurrencyException()
    {
        Product product = CreateProduct(available: 25, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new()
        {
            Products = [product],
            SaveResults = new Queue<Exception?>([new DbUpdateConcurrencyException("Concurrent stock update")])
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeInventoryUpdateAsync(ProductId, new StockInput(CurrentVersion, 20, 10, false), db);

        Assert.IsType<Conflict>(result);
    }

    [Fact]
    public async Task Should_LookupMemberOnlyOnce_When_InventoryUpdateExecutes()
    {
        Product product = CreateProduct(available: 25, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new() { Products = [product] };
        StubMemberDirectory members = new(new MemberSummary(MemberId, "Alice", null));
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeInventoryUpdateAsync(
            ProductId,
            new StockInput(CurrentVersion, 12, 10, true),
            db,
            members: members);

        Assert.IsType<NoContent>(result);
        Assert.Equal(1, members.FindByAccountCalls);
    }

    [Fact]
    public async Task Should_ReturnForbid_When_InventoryUpdateIsUnauthorized()
    {
        Product product = CreateProduct(available: 25, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeInventoryUpdateAsync(
            ProductId,
            new StockInput(CurrentVersion, 20, 10, false),
            db,
            members: new StubMemberDirectory(null));

        Assert.IsType<ForbidHttpResult>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_ReturnValidationProblem_When_InventoryInputIsInvalid()
    {
        Product product = CreateProduct(available: 10, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();
        StockInput invalid = new(CurrentVersion, Available: 3, LowStockThreshold: 0, AutoHide: false);

        IResult result = await InvokeInventoryUpdateAsync(ProductId, invalid, db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Contains("reserved", errors.Keys);
        Assert.Contains("lowStockThreshold", errors.Keys);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_QueueRestockAndDeliverAlerts_When_EmptyActiveProductBecomesAvailable()
    {
        Product product = CreateProduct(state: ProductState.Active, available: 5, reserved: 5, lowStockThreshold: 10);
        StubCatalogueDatabase store = new() { Products = [product] };
        await using CatalogueDbContext db = store.CreateContext();
        StockInput input = new(CurrentVersion, Available: 15, LowStockThreshold: 10, AutoHide: false);

        IResult result = await InvokeInventoryUpdateAsync(ProductId, input, db);

        Assert.IsType<NoContent>(result);
        Assert.Equal(1, store.SaveAttempts);
        Assert.Contains(store.ExecutedQueries, sql => sql.Contains("[catalogue].[RestockRequests]", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(store.ExecutedQueries, sql => sql.Contains("[catalogue].[OutgoingAlerts]", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("stale", false)]
    [InlineData("current", true)]
    [InlineData("lower", false)]
    public void Should_CompareRowversionWithOrdinalEquality_When_MatchesVersionCalled(string? mode, bool expected)
    {
        Product product = CreateProduct();
        string? supplied = mode switch
        {
            "stale" => StaleVersion,
            "current" => CurrentVersion,
            "lower" => CurrentVersion.ToLowerInvariant(),
            _ => mode
        };

        Assert.Equal(expected, ProductChanges.MatchesVersion(product, supplied));
    }

    // ------------------------------------------------------------------
    // DeliveryEndpoints.SaveAsync
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(null, 5.0)]
    [InlineData("Narnia", 5.0)]
    [InlineData("Cork", -1.0)]
    [InlineData("Cork", 1.234)]
    public async Task Should_ReturnValidationProblem_When_DeliveryFeesAreInvalid(string? county, double amount)
    {
        StubCatalogueDatabase store = new();
        await using CatalogueDbContext db = store.CreateContext();
        Dictionary<string, decimal?>? fees = county is null
            ? null
            : new Dictionary<string, decimal?> { [county] = (decimal)amount };

        IResult result = await InvokeDeliverySaveAsync(new DeliveryInput(Guid.Empty, true, fees), db);

        IDictionary<string, string[]> errors = AssertValidationProblem(result);
        Assert.Equal(
            ["Use a listed county and a non-negative euro fee with at most two decimal places."],
            Assert.Contains("", errors));
    }

    [Fact]
    public async Task Should_ReturnConflict_When_DeliveryVersionMismatches()
    {
        DeliverySettings existing = new() { BusinessId = BusinessId, Version = Guid.NewGuid(), Collection = false };
        StubCatalogueDatabase store = new() { DeliverySettings = [existing] };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeDeliverySaveAsync(
            new DeliveryInput(Guid.NewGuid(), true, new Dictionary<string, decimal?> { ["Cork"] = 4.50m }),
            db);

        Assert.IsType<Conflict>(result);
        Assert.Equal(0, store.SaveAttempts);
    }

    [Fact]
    public async Task Should_AddUpdateAndRemoveFees_When_DeliverySaveDiffsCountyFees()
    {
        Guid currentVersion = Guid.NewGuid();
        DeliverySettings existing = new() { BusinessId = BusinessId, Version = currentVersion, Collection = false };
        existing.Fees.Add(new DeliveryFee { BusinessId = BusinessId, County = "Antrim", Amount = 3.00m });
        existing.Fees.Add(new DeliveryFee { BusinessId = BusinessId, County = "Cork", Amount = 4.50m });
        StubCatalogueDatabase store = new() { DeliverySettings = [existing] };
        await using CatalogueDbContext db = store.CreateContext();
        DeliveryInput input = new(
            currentVersion,
            Collection: true,
            Fees: new Dictionary<string, decimal?>
            {
                ["Antrim"] = 0m,
                ["Cork"] = null,
                ["Dublin"] = 7.25m
            });

        IResult result = await InvokeDeliverySaveAsync(input, db);

        Assert.IsType<NoContent>(result);
        Assert.Equal(1, store.SaveAttempts);
        DeliverySettings tracked = Assert.Single(db.ChangeTracker.Entries<DeliverySettings>()).Entity;
        Assert.True(tracked.Collection);
        Assert.NotEqual(currentVersion, tracked.Version);
        Assert.Equal(2, tracked.Fees.Count);
        Assert.Equal(0m, tracked.Fees.Single(f => f.County == "Antrim").Amount);
        Assert.Equal(7.25m, tracked.Fees.Single(f => f.County == "Dublin").Amount);
        Assert.DoesNotContain(tracked.Fees, f => f.County == "Cork");
    }

    [Fact]
    public async Task Should_ReturnConflict_When_DeliverySaveThrowsDuplicatePrimaryKey()
    {
        StubCatalogueDatabase store = new()
        {
            SaveResults = new Queue<Exception?>([
                new DbUpdateException("Duplicate PK", CreateSqlException(SqlErrorChecks.DuplicatePrimaryKey))
            ])
        };
        await using CatalogueDbContext db = store.CreateContext();

        IResult result = await InvokeDeliverySaveAsync(
            new DeliveryInput(Guid.Empty, true, new Dictionary<string, decimal?> { ["Dublin"] = 5.00m }),
            db);

        Assert.IsType<Conflict>(result);
    }

    // ------------------------------------------------------------------
    // Invocation helpers (reflection matches ReportEndpointsTests style)
    // ------------------------------------------------------------------

    private static async Task<IResult> InvokeCatalogueCreateAsync(
        DraftRequest input,
        CatalogueDbContext db,
        SellerBusiness? business = null,
        StubMemberDirectory? members = null,
        StubCommerceDirectory? commerce = null)
    {
        MethodInfo method = typeof(CatalogueEndpoints).GetMethod("CreateAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        StubMemberDirectory memberDirectory = members ?? new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null));
        StubCommerceDirectory commerceDirectory = commerce ?? new StubCommerceDirectory(business ?? CreateBusiness());
        SellerCatalogues catalogues = new(memberDirectory, commerceDirectory);
        FakeTimeProvider clock = new(Now);
        ProductChanges changes = new(db, catalogues, clock);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        using var categories = new CategoryTreeCache(memory);
        object?[] args =
        [
            (Guid?)null,
            input,
            CreateHttpContext(CommerceRole.Wholesaler),
            catalogues,
            changes,
            commerceDirectory,
            db,
            categories,
            clock,
            CancellationToken.None
        ];
        return await (Task<IResult>)method.Invoke(null, args)!;
    }

    private static async Task<IResult> InvokeCatalogueEditAsync(
        Guid id,
        DraftRequest input,
        CatalogueDbContext db,
        SellerBusiness? business = null,
        StubMemberDirectory? members = null,
        StubCommerceDirectory? commerce = null)
    {
        MethodInfo method = typeof(CatalogueEndpoints).GetMethod("EditAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        StubMemberDirectory memberDirectory = members ?? new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null));
        StubCommerceDirectory commerceDirectory = commerce ?? new StubCommerceDirectory(business ?? CreateBusiness());
        SellerCatalogues catalogues = new(memberDirectory, commerceDirectory);
        FakeTimeProvider clock = new(Now);
        ProductChanges changes = new(db, catalogues, clock);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        using var categories = new CategoryTreeCache(memory);
        object?[] args =
        [
            id,
            input,
            CreateHttpContext(CommerceRole.Wholesaler),
            catalogues,
            changes,
            commerceDirectory,
            db,
            categories,
            clock,
            CancellationToken.None
        ];
        return await (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokeProductUploadAsync(
        Guid id,
        string version,
        IFormFileCollection photos,
        CatalogueDbContext db,
        SellerBusiness? business = null)
    {
        MethodInfo method = typeof(ProductChanges).GetMethod("UploadAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        SellerCatalogues catalogues = new(
            new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            new StubCommerceDirectory(business ?? CreateBusiness()));
        ProductChanges changes = new(db, catalogues, new FakeTimeProvider(Now));
        object?[] args =
        [
            id,
            version,
            photos,
            CreateHttpContext(CommerceRole.Wholesaler),
            changes,
            db,
            new PhotoCleaner(),
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokeProductChangeAsync(
        Guid id,
        ProductAction input,
        CatalogueDbContext db,
        SellerBusiness? business = null)
    {
        MethodInfo method = typeof(ProductChanges).GetMethod("ChangeAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        FakeTimeProvider clock = new(Now);
        SellerCatalogues catalogues = new(
            new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            new StubCommerceDirectory(business ?? CreateBusiness()));
        ProductChanges changes = new(db, catalogues, clock);
        object?[] args =
        [
            id,
            input,
            CreateHttpContext(CommerceRole.Wholesaler),
            changes,
            db,
            clock,
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokePriceSaveAsync(
        Guid id,
        PriceInput input,
        CatalogueDbContext db,
        SellerBusiness? business = null)
    {
        MethodInfo method = typeof(PriceEndpoints).GetMethod("SaveAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        SellerCatalogues catalogues = new(
            new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            new StubCommerceDirectory(business ?? CreateBusiness()));
        ProductChanges changes = new(db, catalogues, new FakeTimeProvider(Now));
        object?[] args =
        [
            id,
            input,
            CreateHttpContext(CommerceRole.Wholesaler),
            changes,
            db,
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokeInventoryUpdateAsync(
        Guid id,
        StockInput input,
        CatalogueDbContext db,
        StubMemberDirectory? members = null,
        SellerBusiness? business = null)
    {
        MethodInfo method = typeof(InventoryEndpoints).GetMethod("UpdateAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        StubMemberDirectory memberDirectory = members ?? new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null));
        StubCommerceDirectory commerceDirectory = new(business ?? CreateBusiness());
        FakeTimeProvider clock = new(Now);
        ProductChanges changes = new(db, new SellerCatalogues(memberDirectory, commerceDirectory), clock);
        AlertSender<CatalogueDbContext> alerts = new(db, null!, NullLogger<AlertSender<CatalogueDbContext>>.Instance);
        RestockNotifications restock = new(
            db,
            commerceDirectory,
            new StubBuyerAccounts(),
            clock,
            NullLogger<RestockNotifications>.Instance);

        Dictionary<Type, object> byType = new()
        {
            [typeof(Guid)] = id,
            [typeof(StockInput)] = input,
            [typeof(HttpContext)] = CreateHttpContext(CommerceRole.Wholesaler),
            [typeof(ProductChanges)] = changes,
            [typeof(IMemberDirectory)] = memberDirectory,
            [typeof(ICommerceDirectory)] = commerceDirectory,
            [typeof(CatalogueDbContext)] = db,
            [typeof(AlertSender<CatalogueDbContext>)] = alerts,
            [typeof(RestockNotifications)] = restock,
            [typeof(TimeProvider)] = clock,
            [typeof(CancellationToken)] = CancellationToken.None
        };
        object?[] args = [.. method.GetParameters().Select(p => byType[p.ParameterType])];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static Task<IResult> InvokeDeliverySaveAsync(
        DeliveryInput input,
        CatalogueDbContext db,
        SellerBusiness? business = null)
    {
        MethodInfo method = typeof(DeliveryEndpoints).GetMethod("SaveAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args =
        [
            input,
            CreateHttpContext(CommerceRole.Wholesaler),
            new StubMemberDirectory(new MemberSummary(MemberId, "Alice", null)),
            new StubCommerceDirectory(business ?? CreateBusiness()),
            db,
            CancellationToken.None
        ];
        return (Task<IResult>)method.Invoke(null, args)!;
    }

    private static DefaultHttpContext CreateHttpContext(CommerceRole activeRole)
    {
        DefaultHttpContext context = new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice-account")], "Test"))
        };
        FieldInfo keyField = typeof(CommerceRoleGate).GetField("ActiveRoleItemKey", BindingFlags.Static | BindingFlags.NonPublic)!;
        context.Items[keyField.GetValue(null)!] = activeRole;
        return context;
    }

    private static SellerBusiness CreateBusiness(bool isComplete = true, bool isHidden = false, bool isNotVatRegistered = true) =>
        new(BusinessId, "Valley Farm", isComplete, isHidden, isNotVatRegistered);

    private static Category CreateCategory() => new() { Id = CategoryId, Name = "Vegetables" };

    private static Product CreateProduct(
        ProductState state = ProductState.Draft,
        decimal? unitPrice = 10m,
        bool publishOnCompletion = false,
        int available = 20,
        int reserved = 0,
        int lowStockThreshold = 10) => new()
    {
        Id = ProductId,
        BusinessId = BusinessId,
        SellerRole = CommerceRole.Wholesaler,
        Name = "Carrots",
        Description = "Fresh carrots",
        Sku = "CARROT-1",
        Unit = "box",
        MinimumOrderQuantity = 1,
        CategoryId = CategoryId,
        State = state,
        UnitPrice = unitPrice,
        PublishOnCompletion = publishOnCompletion,
        Available = available,
        Reserved = reserved,
        LowStockThreshold = lowStockThreshold,
        CreatedAtUtc = Now.AddDays(-1),
        Version = CurrentVersionBytes
    };

    private static ProductImage CreateImage(int position) => new()
    {
        Id = Guid.NewGuid(),
        ProductId = ProductId,
        Position = position,
        Content = [1, 2, 3]
    };

    private static DraftRequest CreateDraftRequest() =>
        new("Carrots", "CARROT-1", "Fresh carrots", "box", 1, CategoryId, null, false);

    private static IDictionary<string, string[]> AssertValidationProblem(IResult result)
    {
        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        return details.Errors;
    }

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

    private sealed class StubMemberDirectory(MemberSummary? signedIn) : IMemberDirectory
    {
        public int FindByAccountCalls { get; private set; }

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(signedIn?.Id == id ? signedIn : null);

        public Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken)
        {
            FindByAccountCalls++;
            return Task.FromResult(signedIn);
        }
    }

    private sealed class StubCommerceDirectory(SellerBusiness? business, SellerBusiness? ensuredBusiness = null) : ICommerceDirectory
    {
        public int EnsureBusinessCalls { get; private set; }

        public Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token) =>
            Task.FromResult<List<VisibleSeller>>([]);

        public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) =>
            Task.FromResult(business is { } b && businessIds.Contains(b.Id)
                ? new Dictionary<Guid, Guid> { [b.Id] = MemberId }
                : new Dictionary<Guid, Guid>());

        public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) =>
            Task.FromResult(business);

        public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) =>
            Task.FromResult<SellerBusiness?>(null);

        public Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token)
        {
            EnsureBusinessCalls++;
            return Task.FromResult(business ?? ensuredBusiness ?? throw new InvalidOperationException("No stub business configured."));
        }

        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class StubBuyerAccounts : IBuyerAccounts
    {
        public Task<HashSet<(Guid BusinessId, Guid BuyerId)>> FindBlockedAsync(
            Guid[] businessIds, Guid[] buyerIds, CancellationToken token) =>
            Task.FromResult(new HashSet<(Guid, Guid)>());

        public Task<bool> IsBlockedAsync(Guid businessId, Guid buyerId, CancellationToken token) =>
            Task.FromResult(false);

        public Task<HashSet<Guid>> FindSellersBlockingAsync(Guid buyerId, CancellationToken token) =>
            Task.FromResult(new HashSet<Guid>());
    }

    private sealed class StubCatalogueDatabase
    {
        private static readonly Regex SelectColumnPattern = new(@"\[(?<alias>\w+)\]\.\[(?<col>\w+)\]", RegexOptions.Compiled);

        public List<Product> Products { get; init; } = [];
        public List<Category> Categories { get; init; } = [];
        public List<ProductImage> ProductImages { get; init; } = [];
        public List<DeliverySettings> DeliverySettings { get; init; } = [];
        public bool HasDuplicateSku { get; init; }
        public Queue<Exception?> SaveResults { get; init; } = new();
        public int SaveAttempts { get; private set; }
        public List<object> SavedAddedEntities { get; } = [];
        public List<object> SavedDeletedEntities { get; } = [];
        public List<string> ExecutedQueries { get; } = [];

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
            if (sql.Contains("WHEN EXISTS", StringComparison.OrdinalIgnoreCase))
            {
                bool exists = sql.Contains("[catalogue].[Categories]", StringComparison.OrdinalIgnoreCase)
                    ? Categories.Count > 0
                    : sql.Contains("[catalogue].[ProductImages]", StringComparison.OrdinalIgnoreCase)
                        ? ProductImages.Count > 0
                        : sql.Contains("[catalogue].[Products]", StringComparison.OrdinalIgnoreCase) && HasDuplicateSku;
                return SingleValueReader(typeof(bool), exists);
            }

            if (sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase))
                return SingleValueReader(typeof(int), ProductImages.Count);

            if (sql.Contains("FROM [catalogue].[DeliverySettings]", StringComparison.OrdinalIgnoreCase))
                return BuildDeliverySettingsReader(sql);

            if (sql.Contains("FROM [catalogue].[Products]", StringComparison.OrdinalIgnoreCase))
                return BuildEntityReader(sql, Products, GetProductColumn);

            if (sql.Contains("FROM [catalogue].[Categories]", StringComparison.OrdinalIgnoreCase))
            {
                string? nameFilter = command.Parameters.Cast<DbParameter>()
                    .Select(p => p.Value as string)
                    .FirstOrDefault(v => v is not null);
                List<Category> matching = nameFilter is null
                    ? Categories
                    : [.. Categories.Where(c => string.Equals(c.Name, nameFilter, StringComparison.OrdinalIgnoreCase))];
                return BuildEntityReader(sql, matching, GetCategoryColumn);
            }

            if (sql.Contains("FROM [catalogue].[ProductImages]", StringComparison.OrdinalIgnoreCase))
                return BuildEntityReader(sql, [.. ProductImages.OrderBy(i => i.Position)], GetImageColumn);

            if (sql.Contains("FROM [catalogue].[OutgoingAlerts]", StringComparison.OrdinalIgnoreCase))
                return BuildEmptyReader(sql, GetOutgoingAlertColumnType);

            if (sql.Contains("FROM [catalogue].[RestockRequests]", StringComparison.OrdinalIgnoreCase))
                return BuildEmptyReader(sql, _ => typeof(Guid));

            throw new NotSupportedException($"Unhandled SQL in test stub: {sql}");
        }

        private static List<(string Alias, string Column)> ParseSelectColumns(string sql)
        {
            int selectIndex = sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);
            Match fromMatch = Regex.Match(sql[selectIndex..], @"\sFROM\s", RegexOptions.IgnoreCase);
            string selectClause = sql.Substring(selectIndex, fromMatch.Index);
            return [.. SelectColumnPattern.Matches(selectClause)
                .Select(m => (m.Groups["alias"].Value, m.Groups["col"].Value))];
        }

        private static DbDataReader SingleValueReader(Type type, object value)
        {
            DataTable table = new();
            table.Columns.Add("Value", type);
            table.Rows.Add(value);
            return table.CreateDataReader();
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

        private static DbDataReader BuildEmptyReader(string sql, Func<string, Type> typeSelector)
        {
            List<(string Alias, string Column)> columns = ParseSelectColumns(sql);
            DataTable table = new();
            for (int index = 0; index < columns.Count; index++)
                table.Columns.Add($"c{index}", typeSelector(columns[index].Column));
            return table.CreateDataReader();
        }

        private DbDataReader BuildDeliverySettingsReader(string sql)
        {
            List<(string Alias, string Column)> columns = ParseSelectColumns(sql);
            DataTable table = new();
            for (int index = 0; index < columns.Count; index++)
            {
                (string alias, string col) = columns[index];
                bool isFee = alias.EndsWith('0') || col is "County" or "Amount";
                Type colType = isFee
                    ? col switch
                    {
                        "BusinessId" => typeof(Guid),
                        "County" => typeof(string),
                        "Amount" => typeof(decimal),
                        _ => typeof(object)
                    }
                    : col switch
                    {
                        "BusinessId" or "Version" => typeof(Guid),
                        "Collection" => typeof(bool),
                        _ => typeof(object)
                    };
                table.Columns.Add($"c{index}", colType);
            }

            foreach (DeliverySettings settings in DeliverySettings)
            {
                IReadOnlyList<DeliveryFee?> fees = settings.Fees.Count == 0 ? [null] : [.. settings.Fees];
                foreach (DeliveryFee? fee in fees)
                {
                    object[] values = new object[columns.Count];
                    for (int index = 0; index < columns.Count; index++)
                    {
                        (string alias, string col) = columns[index];
                        bool isFee = alias.EndsWith('0') || col is "County" or "Amount";
                        object? value = isFee
                            ? fee is null
                                ? null
                                : col switch
                                {
                                    "BusinessId" => fee.BusinessId,
                                    "County" => fee.County,
                                    "Amount" => fee.Amount,
                                    _ => null
                                }
                            : col switch
                            {
                                "BusinessId" => settings.BusinessId,
                                "Version" => settings.Version,
                                "Collection" => settings.Collection,
                                _ => null
                            };
                        values[index] = value ?? DBNull.Value;
                    }
                    table.Rows.Add(values);
                }
            }

            return table.CreateDataReader();
        }

        private static (Type Type, object? Value) GetProductColumn(Product p, string col) => col switch
        {
            "Id" => (typeof(Guid), p.Id),
            "AutoHide" => (typeof(bool), p.AutoHide),
            "Available" => (typeof(int), p.Available),
            "Brand" => (typeof(string), p.Brand),
            "BusinessId" => (typeof(Guid), p.BusinessId),
            "CategoryId" => (typeof(Guid), p.CategoryId),
            "CreatedAtUtc" => (typeof(DateTimeOffset), p.CreatedAtUtc),
            "Description" => (typeof(string), p.Description),
            "Highlights" => (typeof(string), p.Highlights),
            "Incoming" => (typeof(int), p.Incoming),
            "IsFinalSale" => (typeof(bool), p.IsFinalSale),
            "LowStockThreshold" => (typeof(int), p.LowStockThreshold),
            "MinimumOrderQuantity" => (typeof(int), p.MinimumOrderQuantity),
            "Name" => (typeof(string), p.Name),
            "PublishOnCompletion" => (typeof(bool), p.PublishOnCompletion),
            "PublishedAtUtc" => (typeof(DateTimeOffset), p.PublishedAtUtc),
            "Reserved" => (typeof(int), p.Reserved),
            "SaleFrom" => (typeof(DateOnly), p.SaleFrom),
            "SalePrice" => (typeof(decimal), p.SalePrice),
            "SaleUntil" => (typeof(DateOnly), p.SaleUntil),
            "SellerRole" => (typeof(int), (int)p.SellerRole),
            "Sku" => (typeof(string), p.Sku),
            "Specifications" => (typeof(string), p.Specifications),
            "State" => (typeof(int), (int)p.State),
            "StockUpdatedAtUtc" => (typeof(DateTimeOffset), p.StockUpdatedAtUtc),
            "Tags" => (typeof(string), p.Tags),
            "Unit" => (typeof(string), p.Unit),
            "UnitPrice" => (typeof(decimal), p.UnitPrice),
            "VatRate" => (typeof(decimal), p.VatRate),
            "Version" => (typeof(byte[]), p.Version),
            _ => throw new NotSupportedException($"Unknown Product column: {col}")
        };

        private static (Type Type, object? Value) GetCategoryColumn(Category c, string col) => col switch
        {
            "Id" => (typeof(Guid), c.Id),
            "Name" => (typeof(string), c.Name),
            "ParentId" => (typeof(Guid), c.ParentId),
            _ => throw new NotSupportedException($"Unknown Category column: {col}")
        };

        private static (Type Type, object? Value) GetImageColumn(ProductImage i, string col) => col switch
        {
            "Id" => (typeof(Guid), i.Id),
            "ProductId" => (typeof(Guid), i.ProductId),
            "Position" => (typeof(int), i.Position),
            "Content" => (typeof(byte[]), i.Content),
            _ => throw new NotSupportedException($"Unknown ProductImage column: {col}")
        };

        private static Type GetOutgoingAlertColumnType(string col) => col switch
        {
            "Id" => typeof(long),
            "AlertId" or "MemberId" or "SubjectId" or "ActorId" => typeof(Guid),
            "Kind" => typeof(int),
            "Title" => typeof(string),
            "CreatedAtUtc" => typeof(DateTimeOffset),
            _ => typeof(object)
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
                DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
                ValueTask.FromResult(InterceptionResult.Suppress());
        }

        private sealed class QueryInterceptor(StubCatalogueDatabase store) : DbCommandInterceptor
        {
            public override InterceptionResult<DbDataReader> ReaderExecuting(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
                InterceptionResult<DbDataReader>.SuppressWithResult(store.ExecuteQuery(command));

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default) =>
                ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(store.ExecuteQuery(command)));
        }

        private sealed class SaveInterceptor(StubCatalogueDatabase store) : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                store.SaveAttempts++;
                if (store.SaveResults.Count > 0 && store.SaveResults.Dequeue() is { } error)
                    throw error;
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
