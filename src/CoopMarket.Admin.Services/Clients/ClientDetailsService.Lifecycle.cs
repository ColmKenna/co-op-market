using System.Globalization;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace CoopMarket.Services.Clients;

public sealed partial class ClientDetailsService
{
    public Task<bool> ToggleClientStatusAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.SetEnabled,
            clientId.Value,
            clientId.Value,
            () => ToggleClientStatusCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private Task<bool> ToggleClientStatusCoreAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return Task.FromResult(false);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.SetEnabled,
            clientId,
            (setTargetName, ct) => TryToggleClientStatusAsync(clientId, now, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<bool>>> TryToggleClientStatusAsync(
        string clientId,
        DateTimeOffset now,
        Action<string> setTargetName,
        CancellationToken cancellationToken)
    {
        (Client? client, TransactionOutcome<SerializableClientMutation<bool>>? notFound) =
            await LoadTrackedClientForLifecycleAsync(
                clientId,
                setTargetName,
                false,
                $"Client '{clientId}' was not found.",
                cancellationToken);
        if (notFound is { } rollback)
            return rollback;

        string targetName = client!.ClientName ?? clientId;
        setTargetName(targetName);
        List<string> corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        client.Enabled = !client.Enabled;

        ClientProperty? disabledAtProperty =
            client.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey);
        if (client.Enabled)
        {
            if (disabledAtProperty is not null) client.Properties.Remove(disabledAtProperty);
        }
        else if (disabledAtProperty is null)
            client.Properties.Add(new ClientProperty
            {
                Key = DisabledAtPropertyKey,
                Value = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
            });

        return TransactionOutcome.Commit(SerializableClientMutation<bool>.Commit(
            true, targetName, $"Client status changed to {(client.Enabled ? "Enabled" : "Disabled")}", corsOrigins));
    }

    public Task<ClientDeleteResult>
        DeleteClientAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            clientId.Value,
            clientId.Value,
            () => DeleteClientCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private Task<ClientDeleteResult> DeleteClientCoreAsync(string clientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return _audit.AuditDeniedAsync(
                AuditAction.Delete, AuditReasonCode.NotFound, clientId, clientId,
                ClientNotFoundMessage,
                ClientDeleteResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                cancellationToken);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.Delete,
            clientId,
            (setTargetName, ct) => TryDeleteClientAsync(clientId, now, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<ClientDeleteResult>>> TryDeleteClientAsync(
        string clientId,
        DateTimeOffset now,
        Action<string> setTargetName,
        CancellationToken cancellationToken)
    {
        (Client? client, TransactionOutcome<SerializableClientMutation<ClientDeleteResult>>? notFound) =
            await LoadTrackedClientForLifecycleAsync(
                clientId,
                setTargetName,
                ClientDeleteResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                ClientNotFoundMessage,
                cancellationToken);
        if (notFound is { } rollback)
            return rollback;

        string clientName = client!.ClientName ?? client.ClientId;
        setTargetName(clientName);
        (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, now);
        if (!canDelete)
        {
            AuditReasonCode reasonCode = client.Enabled
                ? AuditReasonCode.ClientEnabled
                : AuditReasonCode.RetentionPeriod;
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientDeleteResult>.Deny(
                ClientDeleteResult.Failed(deleteBlockReason!, reasonCode), clientName, reasonCode, deleteBlockReason!));
        }

        List<string> corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        _configurationDbContext.Clients.Remove(client);
        return TransactionOutcome.Commit(SerializableClientMutation<ClientDeleteResult>.Commit(
            ClientDeleteResult.Succeeded(), clientName, $"Deleted client '{clientName}'", corsOrigins));
    }

    private async Task<(Client? Client, TransactionOutcome<SerializableClientMutation<TResult>>? NotFoundOutcome)>
        LoadTrackedClientForLifecycleAsync<TResult>(
            string clientId,
            Action<string> setTargetName,
            TResult notFoundResult,
            string notFoundDetails,
            CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
            .Include(c => c.AllowedCorsOrigins)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
        if (client is not null)
            return (client, null);

        setTargetName(clientId);
        return (null, TransactionOutcome.Rollback(SerializableClientMutation<TResult>.Deny(
            notFoundResult, clientId, AuditReasonCode.NotFound, notFoundDetails)));
    }

    public Task<AdminMutationResult> UpdateClientBasicsAsync(ClientId clientId, string clientName, string? description,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.UpdateBasics,
            clientId.Value,
            clientName ?? clientId.Value,
            () => UpdateClientBasicsCoreAsync(clientId.Value, clientName ?? string.Empty, description,
                cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientBasicsCoreAsync(string clientId, string clientName,
        string? description, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        string trimmedName = clientName?.Trim() ?? string.Empty;
        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        ValidationErrorDictionary errors = ValidateClientBasicsInput(clientId, trimmedName, trimmedDescription);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
                "Client basics validation failed.", AdminMutationResult.ValidationFailure(errors), cancellationToken);

        Client? client = await LoadTrackedClientForScalarUpdateAsync(clientId, cancellationToken);
        if (client is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateBasics, AuditReasonCode.NotFound, clientId, trimmedName,
                $"Client '{clientId}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        return await SaveClientBasicsAsync(client, clientId, trimmedName, trimmedDescription, cancellationToken);
    }

    private static ValidationErrorDictionary ValidateClientBasicsInput(
        string clientId, string trimmedName, string? trimmedDescription)
    {
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");
        if (trimmedName.Length == 0)
            errors.AddError("Input.ClientName", "Client Name is required.");
        else if (trimmedName.Length > ValidationConstants.MaxNameLength)
            errors.AddError("Input.ClientName",
                $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");
        if (trimmedDescription is not null && trimmedDescription.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError("Input.Description",
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");
        return errors;
    }

    private async Task<AdminMutationResult> SaveClientBasicsAsync(
        Client client, string clientId, string trimmedName, string? trimmedDescription,
        CancellationToken cancellationToken)
    {
        try
        {
            Duende.IdentityServer.Models.Client proposed = client.ToModel();
            proposed.ClientName = trimmedName;
            proposed.Description = trimmedDescription;
            string? validationError = await ValidateClientAsync(proposed, cancellationToken);
            if (validationError is not null)
                return await _audit.AuditDeniedAsync(
                    AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
                    "Client basics validation failed.",
                    AdminMutationResult.ValidationFailure("Input.ClientName", validationError), cancellationToken);

            client.ClientName = trimmedName;
            client.Description = trimmedDescription;
            await _configurationDbContext.SaveChangesAsync(cancellationToken);
            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            await _audit.AuditSucceededAsync(
                AuditAction.UpdateBasics, clientId, trimmedName,
                $"Updated basic settings for client '{trimmedName}'", cancellationToken);
            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateBasics, clientId, trimmedName, ex, cancellationToken);
            throw;
        }
    }
}