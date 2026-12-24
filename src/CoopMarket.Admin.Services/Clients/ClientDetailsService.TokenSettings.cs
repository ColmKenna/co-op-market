using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace CoopMarket.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientTokenSettingsModel?> GetClientTokenSettingsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        return new ClientTokenSettingsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            AccessTokenLifetime = TokenLifetime.FromSeconds(client.AccessTokenLifetime),
            IdentityTokenLifetime = TokenLifetime.FromSeconds(client.IdentityTokenLifetime),
            RequireConsent = client.RequireConsent,
            AllowOfflineAccess = client.AllowOfflineAccess,
            RefreshToken = ToRefreshTokenSettings(client)
        };
    }

    public Task<AdminMutationResult> UpdateClientTokenSettingsAsync(ClientId clientId,
        ClientTokenSettingsInputModel input, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.UpdateTokenSettings,
            clientId.Value,
            clientId.Value,
            () => UpdateClientTokenSettingsCoreAsync(clientId.Value, input, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientTokenSettingsCoreAsync(string clientId,
        ClientTokenSettingsInputModel input, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        ValidationErrorDictionary errors = ValidateTokenSettingsInput(clientId, input);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateTokenSettings, AuditReasonCode.ValidationFailed, clientId, clientId,
                "Client token settings validation failed.",
                AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        Client? client = await LoadTrackedClientForScalarUpdateAsync(clientId, cancellationToken);
        if (client is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateTokenSettings, AuditReasonCode.NotFound, clientId, clientId,
                $"Client '{clientId}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        string targetName = client.ClientName ?? clientId;
        try
        {
            ValidatedTokenSettings settings = ValidatedTokenSettings.FromInput(input!);
            string? validationError = await ValidateProposedTokenSettingsAsync(client, settings, cancellationToken);
            if (validationError is not null)
                return await _audit.AuditDeniedAsync(
                    AuditAction.UpdateTokenSettings, AuditReasonCode.ValidationFailed, clientId,
                    targetName, "Client token settings validation failed.",
                    AdminMutationResult.ValidationFailure("Input.AccessTokenLifetime", validationError),
                    cancellationToken);

            return await PersistAndAuditTokenSettingsAsync(client, clientId, targetName, settings, cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateTokenSettings, clientId, targetName, ex,
                cancellationToken);
            throw;
        }
    }

    private Task<string?> ValidateProposedTokenSettingsAsync(
        Client client,
        ValidatedTokenSettings settings,
        CancellationToken cancellationToken)
    {
        Client proposedEntity = client.ToModel().ToEntity();
        settings.ApplyTo(proposedEntity);
        return ValidateClientAsync(proposedEntity.ToModel(), cancellationToken);
    }

    private async Task<AdminMutationResult> PersistAndAuditTokenSettingsAsync(
        Client client,
        string clientId,
        string targetName,
        ValidatedTokenSettings settings,
        CancellationToken cancellationToken)
    {
        ClientTokenSettingsAuditValue oldValues = ToAuditValue(client);
        settings.ApplyTo(client);

        await _configurationDbContext.SaveChangesAsync(cancellationToken);
        await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.UpdateTokenSettings,
            clientId,
            targetName,
            "Updated token and consent settings",
            oldValues,
            ToAuditValue(client),
            cancellationToken);

        return AdminMutationResult.Success();
    }

    private static ValidationErrorDictionary ValidateTokenSettingsInput(
        string clientId, ClientTokenSettingsInputModel? input)
    {
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0)
            errors.AddError("Id", "Client ID is required.");
        if (input is null)
        {
            errors.AddError("Input", "Token settings are required.");
            return errors;
        }

        if (!input.AccessTokenLifetime.IsValidAccessToken)
            errors.AddError("Input.AccessTokenLifetime",
                $"Access Token Lifetime must be between {ValidationConstants.MinAccessTokenLifetime} and {ValidationConstants.MaxAccessTokenLifetime} seconds.");
        if (!input.IdentityTokenLifetime.IsValidIdentityToken)
            errors.AddError("Input.IdentityTokenLifetime",
                $"Identity Token Lifetime must be between {ValidationConstants.MinIdentityTokenLifetime} and {ValidationConstants.MaxIdentityTokenLifetime} seconds.");

        if (!input.AllowOfflineAccess)
            return errors;

        RefreshTokenSettings refresh = input.RefreshToken ?? new RefreshTokenSettings();
        if (!refresh.IsAbsoluteLifetimeValid)
            errors.AddError("Input.AbsoluteRefreshTokenLifetime",
                $"Absolute Refresh Token Lifetime must be between {ValidationConstants.MinRefreshTokenLifetime} and {ValidationConstants.MaxAbsoluteRefreshTokenLifetime} seconds.");

        if (!refresh.IsSlidingLifetimeValid)
            errors.AddError("Input.SlidingRefreshTokenLifetime",
                $"Sliding Refresh Token Lifetime must be between {ValidationConstants.MinRefreshTokenLifetime} and {ValidationConstants.MaxSlidingRefreshTokenLifetime} seconds.");

        if (!refresh.IsSlidingValid)
            errors.AddError("Input.SlidingRefreshTokenLifetime",
                "Sliding Refresh Token Lifetime cannot exceed the Absolute Refresh Token Lifetime.");

        return errors;
    }

    private readonly record struct ValidatedTokenSettings(
        int AccessTokenLifetime,
        int IdentityTokenLifetime,
        bool RequireConsent,
        bool AllowOfflineAccess,
        RefreshTokenSettings? RefreshToken)
    {
        public static ValidatedTokenSettings FromInput(ClientTokenSettingsInputModel input) => new(
            input.AccessTokenLifetime.Seconds,
            input.IdentityTokenLifetime.Seconds,
            input.RequireConsent,
            input.AllowOfflineAccess,
            input.AllowOfflineAccess ? input.RefreshToken ?? new RefreshTokenSettings() : null);

        public void ApplyTo(Client entity)
        {
            entity.AccessTokenLifetime = AccessTokenLifetime;
            entity.IdentityTokenLifetime = IdentityTokenLifetime;
            entity.RequireConsent = RequireConsent;
            entity.AllowOfflineAccess = AllowOfflineAccess;
            if (RefreshToken is null)
                return;

            entity.RefreshTokenUsage = (int)RefreshToken.Usage;
            entity.RefreshTokenExpiration = (int)RefreshToken.Expiration;
            entity.AbsoluteRefreshTokenLifetime = RefreshToken.AbsoluteLifetime.Seconds;
            entity.SlidingRefreshTokenLifetime = RefreshToken.SlidingLifetime.Seconds;
        }
    }

    private static RefreshTokenSettings ToRefreshTokenSettings(Client client) => new()
    {
        Usage = (TokenUsage)client.RefreshTokenUsage,
        Expiration = (TokenExpiration)client.RefreshTokenExpiration,
        AbsoluteLifetime = TokenLifetime.FromSeconds(client.AbsoluteRefreshTokenLifetime),
        SlidingLifetime = TokenLifetime.FromSeconds(client.SlidingRefreshTokenLifetime)
    };

    private static ClientTokenSettingsAuditValue ToAuditValue(Client client) => new(
        TokenLifetime.FromSeconds(client.AccessTokenLifetime),
        TokenLifetime.FromSeconds(client.IdentityTokenLifetime),
        client.RequireConsent,
        client.AllowOfflineAccess,
        ToRefreshTokenSettings(client));
}
