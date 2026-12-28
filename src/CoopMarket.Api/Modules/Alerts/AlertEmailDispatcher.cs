using System.Diagnostics.CodeAnalysis;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Sends queued alert emails, fetching each member's current address from the sign-in server on demand.</summary>
internal sealed class AlertEmailDispatcher(
    AlertsDbContext db,
    IMemberDirectory members,
    IAccountDetails accountDetails,
    IApiEmailSender emailSender,
    IOptions<ApiEmailOptions> emailOptions,
    TimeProvider clock,
    ILogger<AlertEmailDispatcher> logger)
{
    public const int BatchSize = 100;
    public const int MaxAttempts = 5;

    private const int RetryBackoffBaseMinutes = 5;
    private const int MaxRetryBackoffMinutes = 60;

    public async Task SendWaitingAsync(CancellationToken cancellationToken)
    {
        if (!emailSender.IsConfigured)
            return;

        DateTimeOffset now = clock.GetUtcNow();
        List<QueuedAlertEmail> waiting = await LoadDueBatchAsync(now, cancellationToken);
        if (waiting.Count == 0)
            return;

        BatchLookupContext context = await LoadBatchContextAsync(waiting, cancellationToken);
        foreach (QueuedAlertEmail item in waiting)
            await ProcessItemAsync(item, context, now, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
    }

    internal static bool IsOptedOut(
        AlertKind kind, Guid memberId, IReadOnlyDictionary<Guid, AlertEmailPreference> preferences) =>
        AlertEmailContent.GroupFor(kind) is { } optional &&
        preferences.TryGetValue(memberId, out AlertEmailPreference? preference) &&
        !preference.IsEnabled(optional);

    internal static bool TryGetDeliverableAccountId(
        QueuedAlertEmail item,
        IReadOnlyDictionary<Guid, AlertEmailPreference> preferences,
        IReadOnlyDictionary<Guid, string> accountIds,
        [NotNullWhen(true)] out string? accountId)
    {
        if (IsOptedOut(item.Kind, item.MemberId, preferences))
        {
            accountId = null;
            return false;
        }

        // The member left or has no active profile anymore.
        return accountIds.TryGetValue(item.MemberId, out accountId);
    }

    internal static int CalculateBackoffMinutes(int attempts) =>
        Math.Min(MaxRetryBackoffMinutes, RetryBackoffBaseMinutes * attempts);

    internal static bool ApplyDeliveryFailure(QueuedAlertEmail item, DateTimeOffset now, out int backoffMinutes)
    {
        item.Attempts++;
        if (item.Attempts >= MaxAttempts)
        {
            backoffMinutes = 0;
            return true;
        }

        backoffMinutes = CalculateBackoffMinutes(item.Attempts);
        item.DueAtUtc = now.AddMinutes(backoffMinutes);
        return false;
    }

    private Task<List<QueuedAlertEmail>> LoadDueBatchAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        db.EmailQueue
            .Where(item => item.DueAtUtc <= now)
            .OrderBy(item => item.DueAtUtc)
            .ThenBy(item => item.CreatedAtUtc)
            .ThenBy(item => item.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

    private async Task<BatchLookupContext> LoadBatchContextAsync(
        List<QueuedAlertEmail> waiting, CancellationToken cancellationToken)
    {
        Guid[] recipientIds = [.. waiting.Select(item => item.MemberId).Distinct()];
        Guid[] nameIds = [.. waiting.Select(item => item.ActorId).OfType<Guid>().Distinct()];

        Dictionary<Guid, AlertEmailPreference> preferences = await db.EmailPreferences.AsNoTracking()
            .Where(preference => recipientIds.Contains(preference.MemberId))
            .ToDictionaryAsync(preference => preference.MemberId, cancellationToken);
        Dictionary<Guid, string> accountIds = await members.FindAccountIdsAsync(recipientIds, cancellationToken);
        Dictionary<Guid, string> actorNames = nameIds.Length > 0
            ? await members.FindNamesAsync(nameIds, cancellationToken)
            : [];

        return new BatchLookupContext(
            preferences,
            accountIds,
            actorNames,
            new Dictionary<string, AccountDetails?>(StringComparer.Ordinal),
            emailOptions.Value.WebsiteUrl);
    }

    private async Task ProcessItemAsync(
        QueuedAlertEmail item, BatchLookupContext context, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!TryGetDeliverableAccountId(item, context.Preferences, context.AccountIds, out string? accountId))
        {
            db.EmailQueue.Remove(item);
            return;
        }

        try
        {
            AccountDetails? details = await GetOrFetchAccountAsync(accountId, context.AccountCache, cancellationToken);
            await TryDeliverItemAsync(item, details, context, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            HandleDeliveryFailure(item, now, error);
        }
    }

    private async Task<AccountDetails?> GetOrFetchAccountAsync(
        string accountId, Dictionary<string, AccountDetails?> accountCache, CancellationToken cancellationToken)
    {
        if (!accountCache.TryGetValue(accountId, out AccountDetails? details))
        {
            details = await accountDetails.GetAsync(accountId, cancellationToken);
            accountCache[accountId] = details;
        }

        return details;
    }

    private async Task TryDeliverItemAsync(
        QueuedAlertEmail item, AccountDetails? details, BatchLookupContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(details?.Email))
        {
            db.EmailQueue.Remove(item);
            return;
        }

        string? actorName = item.ActorId is { } actor ? context.ActorNames.GetValueOrDefault(actor) : null;
        AlertEmailContentData content = AlertEmailContent.Format(
            item.Kind, item.SubjectId, item.Title, actorName, context.WebsiteUrl);
        await emailSender.SendAsync(new ApiEmailMessage(details.Email, content.Subject, content.Body), cancellationToken);
        db.EmailQueue.Remove(item);
    }

    private void HandleDeliveryFailure(QueuedAlertEmail item, DateTimeOffset now, Exception error)
    {
        if (ApplyDeliveryFailure(item, now, out int backoffMinutes))
        {
            logger.LogError(
                error,
                "Alert email {QueuedEmailId} (kind {AlertKind}) for member {MemberId} failed {Attempts} times and was dropped",
                item.Id, item.Kind, item.MemberId, item.Attempts);
            db.EmailQueue.Remove(item);
            return;
        }

        logger.LogWarning(
            error,
            "Alert email {QueuedEmailId} (kind {AlertKind}) for member {MemberId} failed (attempt {Attempts}/{MaxAttempts}); retrying in {Minutes} minutes",
            item.Id, item.Kind, item.MemberId, item.Attempts, MaxAttempts, backoffMinutes);
    }

    private sealed record BatchLookupContext(
        Dictionary<Guid, AlertEmailPreference> Preferences,
        Dictionary<Guid, string> AccountIds,
        Dictionary<Guid, string> ActorNames,
        Dictionary<string, AccountDetails?> AccountCache,
        string WebsiteUrl);
}
