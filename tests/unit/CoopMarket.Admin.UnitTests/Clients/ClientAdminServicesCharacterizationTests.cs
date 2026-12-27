using Duende.IdentityServer;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Validation;
using CoopMarket.Services;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Clients;
using CoopMarket.Services.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace CoopMarket.Admin.UnitTests.Clients;

public sealed class ClientAdminServicesCharacterizationTests : IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FakeTimeProvider _timeProvider = new(FixedNow);
    private readonly List<AdminAuditEvent> _auditEvents = [];
    private readonly Mock<IAuditWriter> _auditWriterMock = new();
    private readonly Mock<IClientConfigurationValidator> _validatorMock = new();
    private readonly Mock<IConfigurationStoreCacheInvalidator> _cacheInvalidatorMock = new();

    public ClientAdminServicesCharacterizationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        using ConfigurationDbContext context = CreateContext();
        context.Database.EnsureCreated();

        _auditWriterMock
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((e, _) => _auditEvents.Add(e))
            .Returns(Task.CompletedTask);

        _validatorMock
            .Setup(v => v.ValidateAsync(It.IsAny<ClientConfigurationValidationContext>(), It.IsAny<CancellationToken>()))
            .Callback<ClientConfigurationValidationContext, CancellationToken>((ctx, _) => ctx.IsValid = true)
            .Returns(Task.CompletedTask);

        _cacheInvalidatorMock
            .Setup(c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _cacheInvalidatorMock
            .Setup(c => c.InvalidateCorsOriginsAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task CreateClientAsync_EmptyScopesInteractivePreset_FallsBackToOpenIdAndProfile()
    {
        await using (ConfigurationDbContext seedContext = CreateContext())
        {
            seedContext.IdentityResources.AddRange(
                new IdentityResource { Name = IdentityServerConstants.StandardScopes.OpenId },
                new IdentityResource { Name = IdentityServerConstants.StandardScopes.Profile });
            await seedContext.SaveChangesAsync();
        }

        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
        {
            ClientId = "interactive-client",
            ClientName = "Interactive Client",
            SelectedPreset = ClientPresetIds.Web,
            RequirePkce = true,
            RequireClientSecret = true,
            GrantTypes = ["authorization_code"],
            RedirectUris = ["https://app.example.com/signin-oidc"],
            CorsOrigins = ["https://app.example.com"],
            AllowedScopes = []
        });

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client saved = await verifyContext.Clients
            .Include(c => c.AllowedScopes)
            .SingleAsync(c => c.ClientId == "interactive-client");

        Assert.Equal(
            [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile],
            saved.AllowedScopes.Select(s => s.Scope).Order(StringComparer.Ordinal).ToList());

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("interactive-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://app.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Create, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
    }

    [Fact]
    public async Task CreateClientAsync_EmptyScopesWhenOpenIdMissing_DeniesAndAuditsValidationFailed()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
        {
            ClientId = "missing-openid",
            ClientName = "Missing OpenId Client",
            SelectedPreset = ClientPresetIds.Web,
            RequirePkce = true,
            RequireClientSecret = true,
            GrantTypes = ["authorization_code"],
            AllowedScopes = []
        });

        Assert.False(result.Success);
        Assert.True(result.Errors.ContainsKey(nameof(ClientCreateInputModel.AllowedScopes)));
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task CreateClientAsync_MachineToMachineWithEmptyScopes_SkipsDefaultScopeFallback()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
        {
            ClientId = "m2m-client",
            ClientName = "M2M Client",
            SelectedPreset = ClientPresetIds.MachineToMachine,
            RequirePkce = false,
            RequireClientSecret = true,
            GrantTypes = ["client_credentials"],
            AllowedScopes = []
        });

        Assert.True(result.Success);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client saved = await verifyContext.Clients
            .Include(c => c.AllowedScopes)
            .SingleAsync(c => c.ClientId == "m2m-client");
        Assert.Empty(saved.AllowedScopes);
    }

    [Fact]
    public async Task CloneClientAsync_ExistingClient_CopiesSettingsGeneratesSecretInvalidatesCachesAndAudits()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "source-client",
            ClientName = "Source Client",
            Enabled = true,
            RequireClientSecret = true,
            RequirePkce = true,
            AllowedGrantTypes = [new ClientGrantType { GrantType = "authorization_code" }],
            AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://source.example.com" }],
            AllowedScopes = [new ClientScope { Scope = "openid" }],
            ClientSecrets = [new ClientSecret { Value = "old-hash", Type = "SharedSecret", Created = FixedNow.UtcDateTime }]
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CloneClientAsync("source-client", new ClientCreateInputModel
        {
            ClientId = "cloned-client",
            ClientName = "Cloned Client",
            Description = "Cloned description"
        });

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client cloned = await verifyContext.Clients
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.AllowedScopes)
            .Include(c => c.ClientSecrets)
            .SingleAsync(c => c.ClientId == "cloned-client");

        Assert.Equal("Cloned Client", cloned.ClientName);
        Assert.Single(cloned.ClientSecrets);
        Assert.NotEqual("old-hash", cloned.ClientSecrets[0].Value);
        Assert.Equal("Initial client secret (cloned)", cloned.ClientSecrets[0].Description);
        Assert.Equal(["https://source.example.com"], cloned.AllowedCorsOrigins.Select(o => o.Origin).ToList());

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("cloned-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://source.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Create, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
    }

    [Fact]
    public async Task GenerateClientSecretAsync_PastExpiration_DeniesWithValidationErrorAndSkipsCacheInvalidation()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientSecretGenerateResult result = await service.GenerateClientSecretAsync(
            ClientId.Create("any-client"),
            "Rotation secret",
            expiration: FixedNow.UtcDateTime);

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(["Expiration date must be in the future."], result.Errors["Expiration"]);

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task GenerateClientSecretAsync_MissingClient_DeniesWithNotFoundAuditAndSkipsCacheInvalidation()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientSecretGenerateResult result = await service.GenerateClientSecretAsync(
            ClientId.Create("missing-client"),
            "Valid description",
            expiration: FixedNow.AddDays(30).UtcDateTime);

        Assert.False(result.Success);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, audit.ReasonCode);
    }

    [Fact]
    public async Task RevokeClientSecretAsync_LastUsableSecretOnConfidentialClient_DeniesAndAudits()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "confidential-client",
            ClientName = "Confidential Client",
            RequireClientSecret = true,
            ClientSecrets =
            [
                new ClientSecret { Value = "only-secret", Type = "SharedSecret", Created = FixedNow.UtcDateTime }
            ]
        });

        int secretId;
        await using (ConfigurationDbContext lookupContext = CreateContext())
            secretId = await lookupContext.Clients
                .Where(c => c.ClientId == "confidential-client")
                .SelectMany(c => c.ClientSecrets)
                .Select(s => s.Id)
                .SingleAsync();

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientSecretRevokeResult result = await service.RevokeClientSecretAsync(
            ClientId.Create("confidential-client"),
            secretId);

        Assert.False(result.Success);
        Assert.Equal(AuditReasonCode.LastUsableSecret.Value, result.ReasonCode);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.RevokeSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.LastUsableSecret, audit.ReasonCode);
        Assert.Equal("Confidential Client", audit.TargetName);
    }

    [Fact]
    public async Task ToggleClientStatusAsync_ExistingClientWithCors_InvalidatesClientAndCorsCachesAndAudits()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "toggle-client",
            ClientName = "Toggle Client",
            Enabled = true,
            AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://toggle.example.com" }]
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        bool toggled = await service.ToggleClientStatusAsync(ClientId.Create("toggle-client"));

        Assert.True(toggled);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("toggle-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://toggle.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.SetEnabled, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal("Toggle Client", audit.TargetName);
        Assert.Equal("Client status changed to Disabled", audit.Details);
    }

    [Fact]
    public async Task ToggleClientStatusAsync_MissingClient_AuditsDeniedAndSkipsCacheInvalidation()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        bool toggled = await service.ToggleClientStatusAsync(ClientId.Create("missing-toggle"));

        Assert.False(toggled);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.SetEnabled, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, audit.ReasonCode);
    }

    [Fact]
    public async Task DeleteClientAsync_EligibleDisabledClient_DeletesInvalidatesClientAndCorsCachesAndAudits()
    {
        DateTime disabledAt = FixedNow.AddDays(-ClientDetailsService.MinimumDisabledDaysBeforeDelete).UtcDateTime;
        await SeedClientAsync(new Client
        {
            ClientId = "delete-client",
            ClientName = "Delete Client",
            Enabled = false,
            AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://delete.example.com" }],
            Properties =
            [
                new ClientProperty
                {
                    Key = ClientDetailsService.DisabledAtPropertyKey,
                    Value = disabledAt.ToString("O")
                }
            ]
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create("delete-client"));

        Assert.True(result.Success);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("delete-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://delete.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Delete, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal("Delete Client", audit.TargetName);
    }

    [Fact]
    public async Task DeleteClientAsync_EnabledClient_DeniesWithClientEnabledAuditAndSkipsCacheInvalidation()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "enabled-client",
            ClientName = "Enabled Client",
            Enabled = true
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create("enabled-client"));

        Assert.False(result.Success);
        Assert.Equal(AuditReasonCode.ClientEnabled.Value, result.ReasonCode);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Delete, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ClientEnabled, audit.ReasonCode);
        Assert.Equal("Enabled Client", audit.TargetName);
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_InvalidFields_DeniesWithCanonicalFieldKeysAndAudit()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        AdminMutationResult result = await service.UpdateClientBasicsAsync(
            ClientId.Create("basics-client"),
            "   ",
            new string('d', ValidationConstants.MaxDescriptionLength + 1));

        Assert.False(result.Succeeded);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(["Client Name is required."], result.Errors["Input.ClientName"]);
        Assert.Equal(
            [$"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters."],
            result.Errors["Input.Description"]);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.UpdateBasics, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task Should_AuditFailedOnceWithClientName_When_UpdateClientTokenSettingsFailsAfterLoadingClient()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "token-fail-client",
            ClientName = "Token Fail Display Name",
            AccessTokenLifetime = 3600,
            IdentityTokenLifetime = 300
        });

        _cacheInvalidatorMock
            .Setup(c => c.InvalidateClientAsync("token-fail-client", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Cache unavailable"));

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateClientTokenSettingsAsync(
                ClientId.Create("token-fail-client"),
                new ClientTokenSettingsInputModel
                {
                    AccessTokenLifetime = TokenLifetime.FromSeconds(1800),
                    IdentityTokenLifetime = TokenLifetime.FromSeconds(300)
                }));

        Assert.Equal("Cache unavailable", ex.Message);
        Assert.True(ex.Data.Contains("CoopMarket.Audit.Client.Failed"));

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.UpdateTokenSettings, audit.Action);
        Assert.Equal(AuditOutcome.Failed, audit.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, audit.ReasonCode);
        Assert.Equal("token-fail-client", audit.TargetId);
        Assert.Equal("Token Fail Display Name", audit.TargetName);
    }

    [Fact]
    public async Task Should_DenyWithValidationFailedWithoutMutatingClient_When_UpdateClientTokenSettingsFailsDuendeValidation()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "token-invalid-duende",
            ClientName = "Token Invalid Duende Client",
            AccessTokenLifetime = 3600,
            IdentityTokenLifetime = 300,
            RequireConsent = false,
            AllowOfflineAccess = false
        });

        _validatorMock
            .Setup(v => v.ValidateAsync(It.IsAny<ClientConfigurationValidationContext>(), It.IsAny<CancellationToken>()))
            .Callback<ClientConfigurationValidationContext, CancellationToken>((ctx, _) =>
            {
                ctx.IsValid = false;
                ctx.ErrorMessage = "Duende rejected token settings.";
            })
            .Returns(Task.CompletedTask);

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        AdminMutationResult result = await service.UpdateClientTokenSettingsAsync(
            ClientId.Create("token-invalid-duende"),
            new ClientTokenSettingsInputModel
            {
                AccessTokenLifetime = TokenLifetime.FromSeconds(7200),
                IdentityTokenLifetime = TokenLifetime.FromSeconds(600),
                RequireConsent = true,
                AllowOfflineAccess = true
            });

        Assert.False(result.Succeeded);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(["Duende rejected token settings."], result.Errors["Input.AccessTokenLifetime"]);
        Assert.False(context.ChangeTracker.HasChanges());

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.UpdateTokenSettings, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
        Assert.Equal("Token Invalid Duende Client", audit.TargetName);
    }

    [Fact]
    public async Task Should_DenyWithNotFoundAuditAndSkipCacheInvalidation_When_DeleteClientWithMissingClient()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create("missing-delete-client"));

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        Assert.Equal(AuditReasonCode.NotFound.Value, result.ReasonCode);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Delete, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, audit.ReasonCode);
        Assert.Equal("missing-delete-client", audit.TargetName);
    }

    [Theory]
    [InlineData(null, "SPA with BFF")]
    [InlineData("authorization_code", "SPA with BFF")]
    [InlineData("client_credentials", "Machine to Machine")]
    [InlineData("hybrid", "Hybrid App")]
    [InlineData("implicit", "Implicit App")]
    [InlineData("urn:ietf:params:oauth:grant-type:device_code", "Device App")]
    [InlineData("custom_grant_type", "Custom Grant Type")]
    [InlineData("  my__custom_grant  ", "My Custom Grant")]
    public async Task Should_DeriveDetailsClientTypeLabel_When_GetClientDetailsAsync(
        string? grantType,
        string expectedClientType)
    {
        var client = new Client
        {
            ClientId = "details-type-client",
            ClientName = "Details Type Client",
            Enabled = true,
            AllowedGrantTypes = grantType is null
                ? []
                : [new ClientGrantType { GrantType = grantType }]
        };
        await SeedClientAsync(client);

        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        ClientDetailsModel? details = await service.GetClientDetailsAsync(ClientId.Create("details-type-client"));

        Assert.NotNull(details);
        Assert.Equal(expectedClientType, details.ClientType);
    }

    [Theory]
    [InlineData(null, "Unknown")]
    [InlineData("authorization_code", "Authorization Code")]
    [InlineData("client_credentials", "Client Credentials")]
    [InlineData("hybrid", "Hybrid")]
    [InlineData("implicit", "Implicit")]
    [InlineData("urn:ietf:params:oauth:grant-type:device_code", "Device Flow")]
    [InlineData("custom_grant_type", "Custom Grant Type")]
    [InlineData("  my__custom_grant  ", "My Custom Grant")]
    public async Task Should_DeriveListClientTypeLabel_When_GetClientsAsync(
        string? grantType,
        string expectedClientType)
    {
        var client = new Client
        {
            ClientId = "list-type-client",
            ClientName = "List Type Client",
            Enabled = true,
            AllowedGrantTypes = grantType is null
                ? []
                : [new ClientGrantType { GrantType = grantType }]
        };
        await SeedClientAsync(client);

        await using ConfigurationDbContext context = CreateContext();
        var service = new ClientListService(context);

        ListResult<ClientListItem> result =
            await service.GetClientsAsync(new ListQuery("list-type-client", Pagination.From(1, 10)));

        ClientListItem item = Assert.Single(result.Items);
        Assert.Equal(expectedClientType, item.ClientType);
    }

    [Theory]
    [InlineData("custom_grant_type", "Custom Grant Type")]
    [InlineData("  my__custom_grant  ", "My Custom Grant")]
    [InlineData("single", "Single")]
    [InlineData("already spaced_value", "Already Spaced Value")]
    [InlineData("___", "")]
    [InlineData("", "")]
    public void Should_FormatGrantTypeWithInvariantTitleCase_When_PrettifyCalled(
        string grantType,
        string expected)
    {
        Assert.Equal(expected, ClientGrantTypes.Prettify(grantType));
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

    private async Task SeedClientAsync(Client client)
    {
        await using ConfigurationDbContext seedContext = CreateContext();
        seedContext.Clients.Add(client);
        await seedContext.SaveChangesAsync();
    }

    private ClientCreateService CreateClientCreateService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _validatorMock.Object, _cacheInvalidatorMock.Object, _timeProvider);

    private ClientDetailsService CreateClientDetailsService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _validatorMock.Object, _timeProvider, _cacheInvalidatorMock.Object);
}
