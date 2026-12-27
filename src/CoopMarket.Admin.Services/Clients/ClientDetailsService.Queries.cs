using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientDetailsModel?> GetClientDetailsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientDetailsRow? client = await LoadClientDetailsRowAsync(clientId.Value, cancellationToken);
        return client is null ? null : MapToClientDetailsModel(client);
    }

    private Task<ClientDetailsRow?> LoadClientDetailsRowAsync(string clientId, CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Where(c => c.ClientId == clientId)
            .Select(c => new ClientDetailsRow
            {
                ClientId = c.ClientId,
                ClientName = c.ClientName,
                Description = c.Description,
                Enabled = c.Enabled,
                RequirePkce = c.RequirePkce,
                RequireClientSecret = c.RequireClientSecret,
                RequireConsent = c.RequireConsent,
                AllowOfflineAccess = c.AllowOfflineAccess,
                AccessTokenLifetime = c.AccessTokenLifetime,
                RedirectUrisCount = c.RedirectUris.Count(),
                CorsOriginsCount = c.AllowedCorsOrigins.Count(),
                SecretsCount = c.ClientSecrets.Count(),
                AllowedScopesCount = c.AllowedScopes.Count(),
                DisabledAtValue = c.Properties
                    .Where(p => p.Key == DisabledAtPropertyKey)
                    .Select(p => p.Value)
                    .FirstOrDefault(),
                AllowedGrantTypes = c.AllowedGrantTypes
                    .OrderBy(g => g.Id)
                    .Select(g => g.GrantType)
                    .ToList(),
                AllowedScopes = c.AllowedScopes
                    .OrderBy(s => s.Id)
                    .Select(s => s.Scope)
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

    private ClientDetailsModel MapToClientDetailsModel(ClientDetailsRow client)
    {
        string grantTypesString = client.AllowedGrantTypes.Count > 0
            ? string.Join(", ", client.AllowedGrantTypes)
            : "None";
        (bool canDelete, string? deleteBlockReason) =
            EvaluateDeleteEligibility(client.Enabled, client.DisabledAtValue, _timeProvider.GetUtcNow());

        return new ClientDetailsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description,
            ClientType = DeriveClientType(client.AllowedGrantTypes.FirstOrDefault()),
            Enabled = client.Enabled,
            RequirePkce = client.RequirePkce,
            RequireClientSecret = client.RequireClientSecret,
            RequireConsent = client.RequireConsent,
            AllowOfflineAccess = client.AllowOfflineAccess,
            AccessTokenLifetime = TokenLifetime.FromSeconds(client.AccessTokenLifetime),
            AllowedGrantTypes = grantTypesString,
            RedirectUrisCount = client.RedirectUrisCount,
            CorsOriginsCount = client.CorsOriginsCount,
            SecretsCount = client.SecretsCount,
            AllowedScopesCount = client.AllowedScopesCount,
            AllowedScopes = client.AllowedScopes,
            CanDelete = canDelete,
            DeleteBlockReason = deleteBlockReason
        };
    }

    public async Task<ClientBasicsModel?> GetClientBasicsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientBasicsRow? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .Where(c => c.ClientId == clientId.Value)
            .Select(c => new ClientBasicsRow(c.ClientId, c.ClientName, c.Description))
            .FirstOrDefaultAsync(cancellationToken);

        if (client is null)
            return null;

        return new ClientBasicsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description
        };
    }

    private sealed class ClientDetailsRow
    {
        public required string ClientId { get; init; }
        public string? ClientName { get; init; }
        public string? Description { get; init; }
        public bool Enabled { get; init; }
        public bool RequirePkce { get; init; }
        public bool RequireClientSecret { get; init; }
        public bool RequireConsent { get; init; }
        public bool AllowOfflineAccess { get; init; }
        public int AccessTokenLifetime { get; init; }
        public int RedirectUrisCount { get; init; }
        public int CorsOriginsCount { get; init; }
        public int SecretsCount { get; init; }
        public int AllowedScopesCount { get; init; }
        public string? DisabledAtValue { get; init; }
        public List<string> AllowedGrantTypes { get; init; } = [];
        public List<string> AllowedScopes { get; init; } = [];
    }

    private sealed record ClientBasicsRow(string ClientId, string? ClientName, string? Description);
}
