using CoopMarket.Services.ApiScopes;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Scopes;
using CoopMarket.Services.Validation;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace CoopMarket.Admin.UnitTests.Scopes;

public sealed class ScopeResourceWorkflowHelperTests : IAsyncLifetime
{
    private const string IdentityResourceCollisionMessage = "An identity resource with this name already exists.";
    private const string ApiScopeCollisionMessage = "An API scope with this name already exists.";

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using ConfigurationDbContext context = CreateContext();
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Should_ReturnIdentityResourceConflict_When_BothExistAndIdentityResourcesCheckedFirst()
    {
        await SeedCollisionResourcesAsync("shared.scope", addIdentityResource: true, addApiScope: true);
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.IdentityResource, auditEvents);

        AdminMutationResult? result = await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
            context, audit, "shared.scope", "Shared Display",
            checkIdentityResourcesFirst: true,
            ApiScopeCollisionMessage,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(AdminMutationStatus.Conflict, result.Status);
        Assert.Equal(IdentityResourceCollisionMessage, result.ErrorMessage);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditAction.Create, auditEvent.Action);
        Assert.Equal(AuditOutcome.Denied, auditEvent.Outcome);
        Assert.Equal(AuditReasonCode.NameCollision, auditEvent.ReasonCode);
        Assert.Equal("shared.scope", auditEvent.TargetId);
        Assert.Equal("Shared Display", auditEvent.TargetName);
        Assert.Equal(IdentityResourceCollisionMessage, auditEvent.Details);
    }

    [Fact]
    public async Task Should_ReturnApiScopeConflict_When_BothExistAndApiScopesCheckedFirst()
    {
        await SeedCollisionResourcesAsync("shared.scope", addIdentityResource: true, addApiScope: true);
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);

        AdminMutationResult? result = await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
            context, audit, "shared.scope", "Shared Display",
            checkIdentityResourcesFirst: false,
            ApiScopeCollisionMessage,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(AdminMutationStatus.Conflict, result.Status);
        Assert.Equal(ApiScopeCollisionMessage, result.ErrorMessage);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditOutcome.Denied, auditEvent.Outcome);
        Assert.Equal(AuditReasonCode.NameCollision, auditEvent.ReasonCode);
        Assert.Equal(ApiScopeCollisionMessage, auditEvent.Details);
    }

    [Fact]
    public async Task Should_ReturnApiScopeConflict_When_OnlyApiScopeExistsAndIdentityResourcesCheckedFirst()
    {
        await SeedCollisionResourcesAsync("orders.read", addIdentityResource: false, addApiScope: true);
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.IdentityResource, auditEvents);

        AdminMutationResult? result = await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
            context, audit, "orders.read", "Orders Read",
            checkIdentityResourcesFirst: true,
            ApiScopeCollisionMessage,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(AdminMutationStatus.Conflict, result.Status);
        Assert.Equal(ApiScopeCollisionMessage, result.ErrorMessage);
        Assert.Single(auditEvents);
    }

    [Fact]
    public async Task Should_ReturnIdentityResourceConflict_When_OnlyIdentityResourceExistsAndApiScopesCheckedFirst()
    {
        await SeedCollisionResourcesAsync("profile.custom", addIdentityResource: true, addApiScope: false);
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);

        AdminMutationResult? result = await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
            context, audit, "profile.custom", "Custom Profile",
            checkIdentityResourcesFirst: false,
            ApiScopeCollisionMessage,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(AdminMutationStatus.Conflict, result.Status);
        Assert.Equal(IdentityResourceCollisionMessage, result.ErrorMessage);
        Assert.Single(auditEvents);
    }

    [Fact]
    public async Task Should_ReturnNullWithoutAuditing_When_NoNameCollisionExists()
    {
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);

        AdminMutationResult? result = await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
            context, audit, "brand.new", "Brand New",
            checkIdentityResourcesFirst: true,
            ApiScopeCollisionMessage,
            CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(auditEvents);
    }

    [Fact]
    public async Task Should_ReturnNotFoundAndAuditDenied_When_DeleteTargetDoesNotExist()
    {
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);
        var scopeUsageService = new Mock<IScopeUsageService>(MockBehavior.Strict);
        var cacheInvalidator = new Mock<IConfigurationStoreCacheInvalidator>(MockBehavior.Strict);

        ApiScopeDeleteResult result = await ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            context,
            scopeUsageService.Object,
            cacheInvalidator.Object,
            audit,
            "missing.scope",
            CreateApiScopeDeleteBehavior(context, "missing.scope"),
            CancellationToken.None);

        Assert.Equal(ApiScopeDeleteResult.NotFound, result);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditAction.Delete, auditEvent.Action);
        Assert.Equal(AuditOutcome.Denied, auditEvent.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, auditEvent.ReasonCode);
        Assert.Equal("missing.scope", auditEvent.TargetId);
        Assert.Equal("missing.scope", auditEvent.TargetName);
        Assert.Equal("API Scope 'missing.scope' was not found.", auditEvent.Details);
        scopeUsageService.VerifyNoOtherCalls();
        cacheInvalidator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_ReturnBlockedAndAuditDeniedWithDisplayName_When_DeleteBlockedByPolicy()
    {
        await SeedApiScopeAsync("protected.scope", "Protected Display");
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);
        var scopeUsageService = new Mock<IScopeUsageService>(MockBehavior.Strict);
        var cacheInvalidator = new Mock<IConfigurationStoreCacheInvalidator>(MockBehavior.Strict);

        ApiScopeDeleteResult result = await ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            context,
            scopeUsageService.Object,
            cacheInvalidator.Object,
            audit,
            "protected.scope",
            CreateApiScopeDeleteBehavior(
                context,
                "protected.scope",
                _ => (AuditReasonCode.ProtectedResource, "API Scope 'protected.scope' is not editable.")),
            CancellationToken.None);

        Assert.Equal(ApiScopeDeleteResult.Blocked, result);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditOutcome.Denied, auditEvent.Outcome);
        Assert.Equal(AuditReasonCode.ProtectedResource, auditEvent.ReasonCode);
        Assert.Equal("Protected Display", auditEvent.TargetName);
        Assert.Equal("API Scope 'protected.scope' is not editable.", auditEvent.Details);
        scopeUsageService.VerifyNoOtherCalls();
        cacheInvalidator.VerifyNoOtherCalls();

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.True(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "protected.scope"));
    }

    [Fact]
    public async Task Should_ReturnBlockedAndAuditDeniedWithDisplayName_When_DeleteTargetReferencedByClients()
    {
        await SeedApiScopeAsync("orders.write", "Orders Write");
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);
        var scopeUsageService = new Mock<IScopeUsageService>();
        scopeUsageService
            .Setup(s => s.GetClientReferenceCountsAsync(It.IsAny<ScopeSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScopeUsageCounts([new KeyValuePair<ScopeName, int>(ScopeName.Create("orders.write"), 2)]));
        var cacheInvalidator = new Mock<IConfigurationStoreCacheInvalidator>(MockBehavior.Strict);

        ApiScopeDeleteResult result = await ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            context,
            scopeUsageService.Object,
            cacheInvalidator.Object,
            audit,
            "orders.write",
            CreateApiScopeDeleteBehavior(context, "orders.write"),
            CancellationToken.None);

        Assert.Equal(ApiScopeDeleteResult.Blocked, result);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditOutcome.Denied, auditEvent.Outcome);
        Assert.Equal(AuditReasonCode.ReferencedResource, auditEvent.ReasonCode);
        Assert.Equal("Orders Write", auditEvent.TargetName);
        Assert.Equal("API Scope 'orders.write' is referenced by one or more clients.", auditEvent.Details);
        cacheInvalidator.VerifyNoOtherCalls();

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.True(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "orders.write"));
    }

    [Fact]
    public async Task Should_DeleteEntityInvalidateCacheAndAuditSucceeded_When_DeleteAllowed()
    {
        await SeedApiScopeAsync("orders.delete", "Orders Delete");
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);
        var scopeUsageService = new Mock<IScopeUsageService>();
        scopeUsageService
            .Setup(s => s.GetClientReferenceCountsAsync(It.IsAny<ScopeSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScopeUsageCounts([]));
        var cacheInvalidator = new Mock<IConfigurationStoreCacheInvalidator>();
        cacheInvalidator
            .Setup(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ApiScopeDeleteResult result = await ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            context,
            scopeUsageService.Object,
            cacheInvalidator.Object,
            audit,
            "orders.delete",
            CreateApiScopeDeleteBehavior(context, "orders.delete"),
            CancellationToken.None);

        Assert.Equal(ApiScopeDeleteResult.Deleted, result);
        cacheInvalidator.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Once);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditAction.Delete, auditEvent.Action);
        Assert.Equal(AuditOutcome.Succeeded, auditEvent.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, auditEvent.ReasonCode);
        Assert.Equal("orders.delete", auditEvent.TargetId);
        Assert.Equal("Orders Delete", auditEvent.TargetName);
        Assert.Equal("Deleted API Scope 'orders.delete'", auditEvent.Details);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.False(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "orders.delete"));
    }

    [Fact]
    public async Task Should_FallbackTargetNameToResourceName_When_DeletedEntityDisplayNameIsNull()
    {
        await SeedApiScopeAsync("orders.nodisplay", displayName: null);
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);
        var scopeUsageService = new Mock<IScopeUsageService>();
        scopeUsageService
            .Setup(s => s.GetClientReferenceCountsAsync(It.IsAny<ScopeSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScopeUsageCounts([]));
        var cacheInvalidator = new Mock<IConfigurationStoreCacheInvalidator>();
        cacheInvalidator
            .Setup(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ApiScopeDeleteResult result = await ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            context,
            scopeUsageService.Object,
            cacheInvalidator.Object,
            audit,
            "orders.nodisplay",
            CreateApiScopeDeleteBehavior(context, "orders.nodisplay"),
            CancellationToken.None);

        Assert.Equal(ApiScopeDeleteResult.Deleted, result);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal("orders.nodisplay", auditEvent.TargetName);
    }

    [Fact]
    public async Task Should_AuditFailedWithDisplayNameAndRethrow_When_DeleteThrowsAfterEntityLoaded()
    {
        await SeedApiScopeAsync("orders.fail", "Orders Fail Display");
        await using ConfigurationDbContext context = CreateContext();
        var auditEvents = new List<AdminAuditEvent>();
        CategoryAuditHelper audit = CreateAuditHelper(AuditCategory.ApiScope, auditEvents);
        var scopeUsageService = new Mock<IScopeUsageService>();
        scopeUsageService
            .Setup(s => s.GetClientReferenceCountsAsync(It.IsAny<ScopeSet>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Simulated failure"));
        var cacheInvalidator = new Mock<IConfigurationStoreCacheInvalidator>(MockBehavior.Strict);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
                context,
                scopeUsageService.Object,
                cacheInvalidator.Object,
                audit,
                "orders.fail",
                CreateApiScopeDeleteBehavior(context, "orders.fail"),
                CancellationToken.None));

        Assert.Equal("Simulated failure", exception.Message);
        AdminAuditEvent auditEvent = Assert.Single(auditEvents);
        Assert.Equal(AuditAction.Delete, auditEvent.Action);
        Assert.Equal(AuditOutcome.Failed, auditEvent.Outcome);
        Assert.Equal("orders.fail", auditEvent.TargetId);
        Assert.Equal("Orders Fail Display", auditEvent.TargetName);
        cacheInvalidator.VerifyNoOtherCalls();

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.True(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "orders.fail"));
    }

    private ConfigurationDbContext CreateContext()
    {
        DbContextOptionsBuilder<ConfigurationDbContext> builder = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(_connection);

        return new ConfigurationDbContext(builder.Options)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
    }

    private async Task SeedCollisionResourcesAsync(string name, bool addIdentityResource, bool addApiScope)
    {
        await using ConfigurationDbContext context = CreateContext();

        if (addIdentityResource)
            context.IdentityResources.Add(new IdentityResource { Name = name, DisplayName = "Identity Display" });

        if (addApiScope)
            context.ApiScopes.Add(new ApiScope { Name = name, DisplayName = "Scope Display" });

        await context.SaveChangesAsync();
    }

    private async Task SeedApiScopeAsync(string name, string? displayName)
    {
        await using ConfigurationDbContext context = CreateContext();
        context.ApiScopes.Add(new ApiScope { Name = name, DisplayName = displayName });
        await context.SaveChangesAsync();
    }

    private static CategoryAuditHelper CreateAuditHelper(AuditCategory category, List<AdminAuditEvent> events)
    {
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((auditEvent, _) => events.Add(auditEvent))
            .Returns(Task.CompletedTask);
        return new CategoryAuditHelper(writer.Object, category);
    }

    private static ScopedResourceDeleteBehavior<ApiScope, ApiScopeDeleteResult> CreateApiScopeDeleteBehavior(
        ConfigurationDbContext context,
        string name,
        Func<ApiScope, (AuditReasonCode Reason, string Details)?>? checkBlocked = null) =>
        new(
            "API Scope",
            ApiScopeDeleteResult.Deleted,
            ApiScopeDeleteResult.NotFound,
            ApiScopeDeleteResult.Blocked,
            ct => context.ApiScopes.FirstOrDefaultAsync(s => s.Name == name, ct),
            scope => scope.DisplayName,
            scope => context.ApiScopes.Remove(scope),
            checkBlocked);
}
