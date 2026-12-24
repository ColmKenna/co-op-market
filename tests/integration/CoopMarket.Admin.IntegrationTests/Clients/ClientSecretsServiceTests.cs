using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Validation;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Clients;
using CoopMarket.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Admin.IntegrationTests.Clients;

public class ClientSecretsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientSecretsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedClientAsync(Client client)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(client.ToEntity());
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnNull_When_GetClientSecretsWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? result =
                await service.GetClientSecretsAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task Should_ReturnMetadataOnly_When_GetClientSecretsWithExistingClient()
    {
        string clientId = "secrets-client-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Secrets Test Client",
            RequireClientSecret = true,
            ClientSecrets = new List<Secret>
            {
                new("hashed-value-1") { Description = "First secret" }
            }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? result = await service.GetClientSecretsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result!.RequireClientSecret);
            Assert.Single(result.Secrets);
            Assert.Equal("First secret", result.Secrets[0].Description);
        });
    }

    [Fact]
    public async Task Should_ProjectNarrowColumnsWithoutSecretValue_When_GetClientSecretsWithExistingClient()
    {
        string clientId = "projected-secrets-" + Guid.NewGuid().ToString("N");
        DateTime expiration1 = new(2027, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime expiration2 = new(2028, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Projected Secrets Client",
            Description = "Unused client description",
            RequireClientSecret = true,
            AccessTokenLifetime = 1800,
            ClientSecrets = new List<Secret>
            {
                new("hashed-secret-value-1") { Description = "First secret", Expiration = expiration1 },
                new("hashed-secret-value-2") { Description = "Second secret", Expiration = expiration2 }
            }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        ClientSecretsModel? result = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            result = await service.GetClientSecretsAsync(ClientId.Create(clientId));
        });

        Assert.NotNull(result);
        Assert.Equal(clientId, result!.ClientId);
        Assert.Equal("Projected Secrets Client", result.ClientName);
        Assert.True(result.RequireClientSecret);
        Assert.Equal(2, result.Secrets.Count);
        Assert.True(result.Secrets[0].Id < result.Secrets[1].Id);
        Assert.Equal("First secret", result.Secrets[0].Description);
        Assert.Equal(expiration1, result.Secrets[0].Expiration);
        Assert.Equal("Second secret", result.Secrets[1].Description);
        Assert.Equal(expiration2, result.Secrets[1].Expiration);

        string[] selectCommands = capture.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.NotEmpty(selectCommands);

        string combinedSql = string.Join("\n", selectCommands);
        Assert.DoesNotContain(".\"Value\"", combinedSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".\"Type\"", combinedSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".\"AccessTokenLifetime\"", combinedSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".\"ProtocolType\"", combinedSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_FallBackToClientId_When_GetClientSecretsWithBlankClientName()
    {
        string clientId = "secrets-blank-name-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "   ",
            RequireClientSecret = false
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? result = await service.GetClientSecretsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.Equal(clientId, result!.ClientName);
            Assert.False(result.RequireClientSecret);
            Assert.Empty(result.Secrets);
        });
    }

    [Fact]
    public async Task Should_AddHashedSecretAndReturnPlaintextOnce_When_GenerateClientSecretWithExistingClient()
    {
        string clientId = "generate-secret-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Generate Secret Client",
            RequireClientSecret = true
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();

            ClientSecretGenerateResult result =
                await service.GenerateClientSecretAsync(ClientId.Create(clientId), "New secret");

            Assert.True(result.Success);
            Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

            Duende.IdentityServer.EntityFramework.Entities.Client entity = await configDb.Clients
                .Include(c => c.ClientSecrets)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Single(entity.ClientSecrets);
            Assert.NotEqual(result.PlaintextSecret, entity.ClientSecrets[0].Value);
        });
    }

    [Fact]
    public async Task Should_ReturnFailure_When_GenerateClientSecretWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretGenerateResult result =
                await service.GenerateClientSecretAsync(ClientId.Create("non-existent-client-id-abc"), null);
            Assert.False(result.Success);
        });
    }

    [Fact]
    public async Task Should_ReturnFieldErrorAndNotMutate_When_GenerateClientSecretWithOverlongDescription()
    {
        string clientId = "generate-secret-validation-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Generate Secret Validation Client",
            RequireClientSecret = true
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();

            ClientSecretGenerateResult result = await service.GenerateClientSecretAsync(
                ClientId.Create(clientId),
                new string('x', ValidationConstants.MaxClientSecretDescriptionLength + 1));

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("Description"));

            Duende.IdentityServer.EntityFramework.Entities.Client entity = await configDb.Clients
                .AsNoTracking()
                .Include(c => c.ClientSecrets)
                .SingleAsync(c => c.ClientId == clientId);
            Assert.Empty(entity.ClientSecrets);
        });
    }

    [Fact]
    public async Task Should_Succeed_When_RevokeClientSecretWithNotLastSecret()
    {
        string clientId = "revoke-not-last-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Revoke Not Last Client",
            RequireClientSecret = true,
            ClientSecrets = new List<Secret>
            {
                new("hashed-1") { Description = "Secret A" },
                new("hashed-2") { Description = "Secret B" }
            }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? secrets = await service.GetClientSecretsAsync(ClientId.Create(clientId));
            int targetId = secrets!.Secrets.First().Id;

            ClientSecretRevokeResult
                result = await service.RevokeClientSecretAsync(ClientId.Create(clientId), targetId);
            Assert.True(result.Success);

            ClientSecretsModel? afterRevoke = await service.GetClientSecretsAsync(ClientId.Create(clientId));
            Assert.Single(afterRevoke!.Secrets);
            Assert.DoesNotContain(afterRevoke.Secrets, s => s.Id == targetId);
        });
    }

    [Fact]
    public async Task Should_BeBlocked_When_RevokeClientSecretWithLastSecretOnConfidentialClient()
    {
        string clientId = "revoke-last-confidential-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Revoke Last Confidential Client",
            RequireClientSecret = true,
            ClientSecrets = new List<Secret>
            {
                new("hashed-only") { Description = "Only secret" }
            }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? secrets = await service.GetClientSecretsAsync(ClientId.Create(clientId));
            int targetId = secrets!.Secrets.Single().Id;

            ClientSecretRevokeResult
                result = await service.RevokeClientSecretAsync(ClientId.Create(clientId), targetId);

            Assert.False(result.Success);
            Assert.Contains("last usable secret", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(AuditReasonCode.LastUsableSecret, result.ReasonCode);

            ClientSecretsModel? afterAttempt = await service.GetClientSecretsAsync(ClientId.Create(clientId));
            Assert.Single(afterAttempt!.Secrets);
        });
    }

    [Fact]
    public async Task Should_Succeed_When_RevokeClientSecretWithLastSecretOnPublicClient()
    {
        // Client does not require a secret to authenticate, so removing its last stray secret is safe.
        string clientId = "revoke-last-public-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Revoke Last Public Client",
            RequireClientSecret = false,
            ClientSecrets = new List<Secret>
            {
                new("hashed-stray") { Description = "Stray secret" }
            }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? secrets = await service.GetClientSecretsAsync(ClientId.Create(clientId));
            int targetId = secrets!.Secrets.Single().Id;

            ClientSecretRevokeResult
                result = await service.RevokeClientSecretAsync(ClientId.Create(clientId), targetId);
            Assert.True(result.Success);

            ClientSecretsModel? afterRevoke = await service.GetClientSecretsAsync(ClientId.Create(clientId));
            Assert.Empty(afterRevoke!.Secrets);
        });
    }

    [Fact]
    public async Task Should_ReturnFailure_When_RevokeClientSecretWithNonExistentSecret()
    {
        string clientId = "revoke-nonexistent-secret-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Revoke Nonexistent Secret Client",
            RequireClientSecret = true,
            ClientSecrets = new List<Secret> { new("hashed") { Description = "A" } }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretRevokeResult result = await service.RevokeClientSecretAsync(ClientId.Create(clientId), -1);
            Assert.False(result.Success);
        });
    }

    [Fact]
    public async Task Should_ReturnFailure_When_RevokeClientSecretWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService service = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretRevokeResult result =
                await service.RevokeClientSecretAsync(ClientId.Create("non-existent-client-id-abc"), 1);
            Assert.False(result.Success);
        });
    }

    [Fact]
    public async Task Should_UseInjectedTimeProviderForExpirationAndCreatedTimestamp_When_GenerateClientSecret()
    {
        string clientId = "generate-secret-time-" + Guid.NewGuid().ToString("N");
        var now = new DateTimeOffset(2026, 9, 10, 15, 30, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(now);

        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "TimeProvider Secret Client",
            RequireClientSecret = true
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            var service = new ClientDetailsService(
                configDb,
                sp.GetRequiredService<IAuditWriter>(),
                sp.GetRequiredService<IClientConfigurationValidator>(),
                fakeTime,
                sp.GetRequiredService<IConfigurationStoreCacheInvalidator>());

            // Past expiration is rejected
            ClientSecretGenerateResult pastResult = await service.GenerateClientSecretAsync(
                ClientId.Create(clientId), "Past", now.AddMinutes(-1).UtcDateTime);
            Assert.False(pastResult.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, pastResult.Status);
            Assert.True(pastResult.Errors.ContainsKey("Expiration"));

            // Exact current time expiration is rejected
            ClientSecretGenerateResult boundaryResult = await service.GenerateClientSecretAsync(
                ClientId.Create(clientId), "Boundary", now.UtcDateTime);
            Assert.False(boundaryResult.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, boundaryResult.Status);
            Assert.True(boundaryResult.Errors.ContainsKey("Expiration"));

            // Strictly future expiration succeeds and stamps Created with fakeTime
            DateTime expectedExpiration = now.AddHours(1).UtcDateTime;
            ClientSecretGenerateResult futureResult = await service.GenerateClientSecretAsync(
                ClientId.Create(clientId), "Valid secret", expectedExpiration);
            Assert.True(futureResult.Success);

            // Advance clock and generate a second secret
            fakeTime.Advance(TimeSpan.FromMinutes(20));
            DateTimeOffset advancedNow = fakeTime.GetUtcNow();
            ClientSecretGenerateResult secondResult = await service.GenerateClientSecretAsync(
                ClientId.Create(clientId), "Second secret", advancedNow.AddHours(1).UtcDateTime);
            Assert.True(secondResult.Success);

            Duende.IdentityServer.EntityFramework.Entities.Client entity = await configDb.Clients
                .AsNoTracking()
                .Include(c => c.ClientSecrets)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Equal(2, entity.ClientSecrets.Count);
            Assert.Equal(now.UtcDateTime,
                entity.ClientSecrets.Single(s => s.Description == "Valid secret").Created);
            Assert.Equal(advancedNow.UtcDateTime,
                entity.ClientSecrets.Single(s => s.Description == "Second secret").Created);
        });
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task Should_RequireAnotherUnexpiredSecret_When_RevokingSecretForConfidentialClient(int remainingOffset, bool allowed)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow().UtcDateTime;
        string id = Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = id,
            ClientName = "Expiring credentials",
            RequireClientSecret = true,
            ClientSecrets =
            [
                new Secret("target") { Description = "target", Expiration = now.AddHours(allowed ? -1 : 1) },
                new Secret("other") { Description = "other", Expiration = now.AddSeconds(remainingOffset) }
            ]
        });
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = new ClientDetailsService(sp.GetRequiredService<ConfigurationDbContext>(),
                sp.GetRequiredService<IAuditWriter>(), sp.GetRequiredService<IClientConfigurationValidator>(),
                clock, sp.GetRequiredService<IConfigurationStoreCacheInvalidator>());
            var clientId = ClientId.Create(id);
            var secrets = await service.GetClientSecretsAsync(clientId);
            int target = secrets!.Secrets.Single(s => s.Description == "target").Id;
            var result = await service.RevokeClientSecretAsync(clientId, target);
            Assert.Equal(allowed, result.Success);
            if (!allowed) Assert.Equal(AuditReasonCode.LastUsableSecret, result.ReasonCode);
            var after = await service.GetClientSecretsAsync(clientId);
            Assert.Equal(!allowed, after!.Secrets.Any(s => s.Id == target));
        });
    }
}
