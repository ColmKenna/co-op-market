using CoopMarket.Services.Apis;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Scopes;
using CoopMarket.Services.Secrets;
using CoopMarket.Services.Validation;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Moq;
using static Duende.IdentityServer.Models.HashExtensions;

namespace CoopMarket.Admin.UnitTests.Apis;

public sealed class ApiResourceEditorServiceSecretsTests : IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FakeTimeProvider _timeProvider = new(FixedNow);
    private readonly List<AdminAuditEvent> _auditEvents = [];
    private readonly Mock<IAuditWriter> _auditWriterMock = new();
    private readonly Mock<IConfigurationStoreCacheInvalidator> _cacheInvalidatorMock = new();

    public ApiResourceEditorServiceSecretsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        using ConfigurationDbContext context = CreateContext();
        context.Database.EnsureCreated();

        _auditWriterMock
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((e, _) => _auditEvents.Add(e))
            .Returns(Task.CompletedTask);

        _cacheInvalidatorMock
            .Setup(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task Should_ReturnValidationFailureAndAuditDenied_When_ResourceNameIsEmptyOrWhitespace()
    {
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create("   "), "Valid description", FixedNow.UtcDateTime.AddDays(7)));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Null(result.PlaintextSecret);
        Assert.Equal(["API Resource name is required."], result.Errors["Name"]);

        _cacheInvalidatorMock.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditCategory.ApiResource, audit.Category);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
        Assert.Equal(string.Empty, audit.TargetId);
        Assert.Equal(string.Empty, audit.TargetName);
        Assert.Equal("API Resource secret validation failed.", audit.Details);
    }

    [Fact]
    public async Task Should_ReturnValidationFailureAndAuditDenied_When_ResourceNameHasInvalidCharacters()
    {
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create("invalid resource name"), "Valid description", null));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Null(result.PlaintextSecret);
        Assert.Equal(["API Resource name contains invalid characters."], result.Errors["Name"]);

        _cacheInvalidatorMock.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
        Assert.Equal("invalid resource name", audit.TargetName);
    }

    [Fact]
    public async Task Should_ReturnValidationFailureAndAuditDenied_When_ResourceNameExceedsMaxLength()
    {
        string overlongName = new('a', ValidationConstants.MaxNameLength + 1);
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create(overlongName), null, null));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(
            [$"API Resource name cannot exceed {ValidationConstants.MaxNameLength} characters."],
            result.Errors["Name"]);

        _cacheInvalidatorMock.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task Should_ReturnValidationFailureAndAuditDenied_When_DescriptionExceedsMaxLength()
    {
        string overlongDescription = new('d', ValidationConstants.MaxSecretDescriptionLength + 1);
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create("payments-api"), overlongDescription, null));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Null(result.PlaintextSecret);
        Assert.Equal(
            [$"Description cannot exceed {ValidationConstants.MaxSecretDescriptionLength} characters."],
            result.Errors["Secret.Description"]);

        _cacheInvalidatorMock.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
        Assert.Equal("payments-api", audit.TargetName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Should_ReturnValidationFailureAndAuditDenied_When_ExpirationIsNotInTheFuture(int offsetSeconds)
    {
        DateTime expiration = FixedNow.UtcDateTime.AddSeconds(offsetSeconds);
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create("payments-api"), "Rotation secret", expiration));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Null(result.PlaintextSecret);
        Assert.Equal(["Secret expiration date must be in the future."], result.Errors["Secret.Expiration"]);

        _cacheInvalidatorMock.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
        Assert.Equal("API Resource secret validation failed.", audit.Details);
    }

    [Fact]
    public async Task Should_CollectAllValidationErrors_When_MultipleInputsAreInvalid()
    {
        string overlongDescription = new('x', ValidationConstants.MaxSecretDescriptionLength + 1);
        DateTime pastExpiration = FixedNow.UtcDateTime.AddMinutes(-5);
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create("bad name"), overlongDescription, pastExpiration));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.True(result.Errors.ContainsKey("Name"));
        Assert.True(result.Errors.ContainsKey("Secret.Description"));
        Assert.True(result.Errors.ContainsKey("Secret.Expiration"));
    }

    [Fact]
    public async Task Should_ReturnNotFoundAndAuditDenied_When_ApiResourceDoesNotExist()
    {
        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(
                ScopeName.Create("missing-api"),
                "Primary secret",
                FixedNow.UtcDateTime.AddDays(30)));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        Assert.Null(result.PlaintextSecret);

        _cacheInvalidatorMock.Verify(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()), Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditCategory.ApiResource, audit.Category);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, audit.ReasonCode);
        Assert.Equal("missing-api", audit.TargetId);
        Assert.Equal("missing-api", audit.TargetName);
        Assert.Equal("API Resource 'missing-api' was not found.", audit.Details);
    }

    [Fact]
    public async Task Should_PersistHashedSecretInvalidateCacheAndAuditSucceeded_When_InputIsValid()
    {
        await SeedApiResourceAsync("payments-api");

        DateTime expectedExpiration = FixedNow.UtcDateTime.AddDays(30);
        List<string> callOrder = [];

        _cacheInvalidatorMock
            .Setup(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                await using ConfigurationDbContext checkContext = CreateContext();
                int persistedCount = await checkContext.ApiResources
                    .Where(r => r.Name == "payments-api")
                    .SelectMany(r => r.Secrets)
                    .CountAsync(ct);
                callOrder.Add(persistedCount == 1 ? "InvalidateResourcesAfterSave" : "InvalidateResourcesBeforeSave");
            });

        _auditWriterMock
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((e, _) =>
            {
                callOrder.Add("AuditSucceeded");
                _auditEvents.Add(e);
            })
            .Returns(Task.CompletedTask);

        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(
                new ScopeName("  payments-api  "),
                "  Primary secret  ",
                expectedExpiration));

        Assert.True(result.Success);
        Assert.Equal(AdminMutationStatus.Succeeded, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await using ConfigurationDbContext verifyContext = CreateContext();
        ApiResource saved = await verifyContext.ApiResources
            .Include(r => r.Secrets)
            .SingleAsync(r => r.Name == "payments-api");

        ApiResourceSecret secret = Assert.Single(saved.Secrets);
        Assert.Equal("Primary secret", secret.Description);
        Assert.Equal(result.PlaintextSecret!.Sha256(), secret.Value);
        Assert.NotEqual(result.PlaintextSecret, secret.Value);
        Assert.Equal(SecretType.SharedSecret.ToSecretTypeValue(), secret.Type);
        Assert.Equal(expectedExpiration, secret.Expiration);
        Assert.Equal(FixedNow.UtcDateTime, secret.Created);

        Assert.Equal(["InvalidateResourcesAfterSave", "AuditSucceeded"], callOrder);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditCategory.ApiResource, audit.Category);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, audit.ReasonCode);
        Assert.Equal("payments-api", audit.TargetId);
        Assert.Equal("payments-api", audit.TargetName);
        Assert.Equal("Added secret to API Resource", audit.Details);
    }

    [Fact]
    public async Task Should_NormalizeWhitespaceDescriptionToNullAndAllowNullExpiration_When_CreatingValidSecret()
    {
        await SeedApiResourceAsync("orders-api");

        await using ConfigurationDbContext context = CreateContext();
        ApiResourceEditorService service = CreateService(context);

        ApiResourceAddSecretResult result = await service.AddSecretAsync(
            new AddApiResourceSecretCommand(ScopeName.Create("orders-api"), "   ", null));

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await using ConfigurationDbContext verifyContext = CreateContext();
        ApiResource saved = await verifyContext.ApiResources
            .Include(r => r.Secrets)
            .SingleAsync(r => r.Name == "orders-api");

        ApiResourceSecret secret = Assert.Single(saved.Secrets);
        Assert.Null(secret.Description);
        Assert.Null(secret.Expiration);
        Assert.Equal(FixedNow.UtcDateTime, secret.Created);
    }

    private ConfigurationDbContext CreateContext()
    {
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(_connection)
            .Options;

        return new ConfigurationDbContext(options)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
    }

    private async Task SeedApiResourceAsync(string name)
    {
        await using ConfigurationDbContext seedContext = CreateContext();
        seedContext.ApiResources.Add(new ApiResource { Name = name, Enabled = true });
        await seedContext.SaveChangesAsync();
    }

    private ApiResourceEditorService CreateService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _timeProvider, _cacheInvalidatorMock.Object);
}
