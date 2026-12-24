using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Caching;
using CoopMarket.Services.Secrets;
using CoopMarket.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Services.Apis;

public sealed partial class ApiResourceEditorService : IApiResourceEditorService
{
    private readonly CategoryAuditHelper _audit;
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext;
    private readonly TimeProvider _timeProvider;

    public ApiResourceEditorService(
        ConfigurationDbContext configurationDbContext,
        IAuditWriter auditWriter,
        TimeProvider? timeProvider = null,
        IConfigurationStoreCacheInvalidator? cacheInvalidator = null)
    {
        _configurationDbContext = configurationDbContext;
        _audit = new CategoryAuditHelper(auditWriter, AuditCategory.ApiResource);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cacheInvalidator = cacheInvalidator ?? NoOpConfigurationStoreCacheInvalidator.Instance;
    }

    public Task<List<string>> GetAllApiScopeNamesAsync(CancellationToken cancellationToken = default) =>
        _configurationDbContext.ApiScopes
            .AsNoTracking()
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .ToListAsync(cancellationToken);

    private Task<ApiResourceRow?> LoadResourceRowAsync(string name, CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .AsNoTracking()
            .AsSplitQuery()
            .Where(r => r.Name == name)
            .Select(r => new ApiResourceRow
            {
                Name = r.Name,
                DisplayName = r.DisplayName,
                Description = r.Description,
                Enabled = r.Enabled,
                Secrets = r.Secrets
                    .Select(s => new ApiResourceSecretRow
                    {
                        Id = s.Id,
                        Description = s.Description,
                        Type = s.Type,
                        Expiration = s.Expiration,
                        Created = s.Created
                    })
                    .ToList(),
                Scopes = r.Scopes
                    .Select(s => s.Scope)
                    .ToList(),
                Claims = r.UserClaims
                    .Select(c => c.Type)
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceAsync(string name, CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceWithSecretAsync(string name, int secretId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .Include(r => r.Secrets.Where(s => s.Id == secretId))
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceWithScopeAsync(string name, string scopeName,
        CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .Include(r => r.Scopes.Where(s => s.Scope == scopeName))
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceWithClaimAsync(string name, string claimType,
        CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .Include(r => r.UserClaims.Where(c => c.Type == claimType))
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private static ApiResourceEditorModel MapToEditorModel(ApiResourceRow resource)
    {
        return new ApiResourceEditorModel
        {
            IsNew = false,
            Name = resource.Name,
            DisplayName = resource.DisplayName,
            Description = resource.Description,
            Enabled = resource.Enabled,
            Secrets = resource.Secrets
                .OrderByDescending(s => s.Created)
                .Select(s => new ApiResourceSecretItem
                {
                    Id = s.Id,
                    Description = s.Description,
                    Type = s.Type.ParseSecretType(),
                    Expiration = s.Expiration,
                    Created = s.Created
                })
                .ToList(),
            Scopes = resource.Scopes.Order().ToList(),
            Claims = resource.Claims.Order().ToList()
        };
    }

    private sealed class ApiResourceRow
    {
        public required string Name { get; init; }
        public string? DisplayName { get; init; }
        public string? Description { get; init; }
        public bool Enabled { get; init; }
        public List<ApiResourceSecretRow> Secrets { get; init; } = [];
        public List<string> Scopes { get; init; } = [];
        public List<string> Claims { get; init; } = [];
    }

    private sealed class ApiResourceSecretRow
    {
        public int Id { get; init; }
        public string? Description { get; init; }
        public required string Type { get; init; }
        public DateTime? Expiration { get; init; }
        public DateTime Created { get; init; }
    }
}