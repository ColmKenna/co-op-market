using Duende.IdentityModel;
using Duende.IdentityServer.EntityFramework.Entities;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Scopes;
using CoopMarket.Services.Secrets;
using CoopMarket.Services.Validation;
using static Duende.IdentityServer.Models.HashExtensions;

namespace CoopMarket.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<ApiResourceAddSecretResult> AddSecretAsync(
        AddApiResourceSecretCommand command,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(command?.ResourceName.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.GenerateSecret,
            resourceName,
            resourceName,
            () => AddSecretCoreAsync(resourceName, command?.Description, command?.ExpirationUtc, cancellationToken),
            cancellationToken);
    }

    private async Task<ApiResourceAddSecretResult> AddSecretCoreAsync(
        string name, string? rawDescription, DateTime? expiration,
        CancellationToken cancellationToken = default)
    {
        (string normalizedName, string? description, ValidationErrorDictionary errors) =
            ValidateAddSecretInput(name, rawDescription, expiration);
        if (errors.HasErrors)
        {
            await _audit.AuditDeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.ValidationFailed,
                normalizedName, normalizedName, "API Resource secret validation failed.", cancellationToken);
            return ApiResourceAddSecretResult.ValidationFailure(errors);
        }

        ApiResource? entity = await LoadTrackedResourceAsync(normalizedName, cancellationToken);
        if (entity is null)
        {
            await _audit.AuditDeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.NotFound,
                normalizedName, normalizedName, $"API Resource '{normalizedName}' was not found.", cancellationToken);
            return ApiResourceAddSecretResult.NotFound;
        }

        (string plaintextSecret, ApiResourceSecret secret) = CreateApiResourceSecret(description, expiration);
        entity.Secrets ??= [];
        entity.Secrets.Add(secret);

        await _configurationDbContext.SaveChangesAsync(cancellationToken);
        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);
        await _audit.AuditSucceededAsync(
            AuditAction.GenerateSecret, normalizedName, normalizedName,
            "Added secret to API Resource", cancellationToken);

        return ApiResourceAddSecretResult.Succeeded(plaintextSecret);
    }

    private (string Name, string? Description, ValidationErrorDictionary Errors) ValidateAddSecretInput(
        string name,
        string? rawDescription,
        DateTime? expiration)
    {
        string normalizedName = TrimOrEmpty(name);
        string? description = NormalizeNullableString(rawDescription);
        var errors = new ValidationErrorDictionary();

        AddIdentifierError(errors, "Name", "API Resource", normalizedName);

        if (description is not null && description.Length > ValidationConstants.MaxSecretDescriptionLength)
            errors.AddError("Secret.Description",
                $"Description cannot exceed {ValidationConstants.MaxSecretDescriptionLength} characters.");

        if (expiration.HasValue && expiration.Value <= _timeProvider.GetUtcNow().UtcDateTime)
            errors.AddError("Secret.Expiration", "Secret expiration date must be in the future.");

        return (normalizedName, description, errors);
    }

    private (string PlaintextSecret, ApiResourceSecret Secret) CreateApiResourceSecret(
        string? description,
        DateTime? expiration)
    {
        string plaintextSecret = CryptoRandom.CreateUniqueId();
        var secret = new ApiResourceSecret
        {
            Description = description,
            Value = plaintextSecret.Sha256(),
            Type = SecretType.SharedSecret.ToSecretTypeValue(),
            Expiration = expiration,
            Created = _timeProvider.GetUtcNow().UtcDateTime
        };

        return (plaintextSecret, secret);
    }

    public Task<AdminMutationResult> RevokeSecretAsync(ScopeName name, int secretId,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(name.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.RevokeSecret,
            resourceName,
            resourceName,
            () => RevokeSecretCoreAsync(resourceName, secretId, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> RevokeSecretCoreAsync(string name, int secretId,
        CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        ApiResource? entity = await LoadTrackedResourceWithSecretAsync(name, secretId, cancellationToken);
        ApiResourceSecret? secret = entity?.Secrets.FirstOrDefault(s => s.Id == secretId);
        if (entity is null || secret is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.RevokeSecret, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' or secret {secretId} was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        entity.Secrets.Remove(secret);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.RevokeSecret, name, name,
            "Revoked secret from API Resource", cancellationToken);

        return AdminMutationResult.Success();
    }
}