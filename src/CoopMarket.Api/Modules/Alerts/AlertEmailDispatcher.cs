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

        List<QueuedAlertEmail> waiting = await LoadDueBatchAsync(clock.GetUtcNow(), cancellationToken);
        if (waiting.Count == 0)
            return;

        await using IApiEmailSession session = emailSender.OpenSession();
        BatchLookupContext context = await LoadBatchContextAsync(waiting, session, cancellationToken);
        foreach (QueuedAlertEmail item in waiting)
            await ProcessItemAsync(item, context, cancellationToken);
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

    private Task<List<QueuedAlertEmail>> LoadDueBatchAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        db.EmailQueue.AsNoTracking()
            .Where(item => item.DueAtUtc <= now)
            .OrderBy(item => item.DueAtUtc)
            .ThenBy(item => item.CreatedAtUtc)
            .ThenBy(item => item.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

    private async Task<BatchLookupContext> LoadBatchContextAsync(
        List<QueuedAlertEmail> waiting, IApiEmailSession session, CancellationToken cancellationToken)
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

        var deliverable = waiting
            .Where(item => !IsOptedOut(item.Kind, item.MemberId, preferences) && accountIds.ContainsKey(item.MemberId))
            .Select(item => accountIds[item.MemberId]);
        return new BatchLookupContext(
            preferences,
            accountIds,
            actorNames,
            await EmailRecipients.LoadAsync(accountDetails, deliverable, cancellationToken),
            session,
            emailOptions.Value.WebsiteUrl);
    }

    private async Task ProcessItemAsync(QueuedAlertEmail item, BatchLookupContext context, CancellationToken cancellationToken)
    {
        IQueryable<QueuedAlertEmail> queued = db.EmailQueue.Where(email => email.Id == item.Id);
        if (!TryGetDeliverableAccountId(item, context.Preferences, context.AccountIds, out string? accountId))
        {
            await queued.ExecuteDeleteAsync(cancellationToken);
            return;
        }

        int attempt = item.Attempts + 1;
        // Counted from this moment, because the emails before this one may have taken minutes.
        DateTimeOffset retryAt = clock.GetUtcNow().AddMinutes(CalculateBackoffMinutes(attempt));
        // Another copy of the API may have read the same email. Whoever changes the time first sends it.
        if (await queued.Where(email => email.DueAtUtc == item.DueAtUtc).ExecuteUpdateAsync(
                update => update.SetProperty(email => email.DueAtUtc, retryAt).SetProperty(email => email.Attempts, attempt),
                cancellationToken) == 0)
            return;

        try
        {
            await SendAsync(item, context.Recipients.EmailFor(accountId), context, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogDeliveryFailure(item, attempt, error);
            if (attempt < MaxAttempts)
                return;
        }

        // Even when the API is stopping: an email that was sent and stays in the queue would be sent again.
        await queued.ExecuteDeleteAsync(CancellationToken.None);
    }

    private static async Task SendAsync(
        QueuedAlertEmail item, string? email, BatchLookupContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email))
            return;

        string? actorName = item.ActorId is { } actor ? context.ActorNames.GetValueOrDefault(actor) : null;
        AlertEmailContentData content = AlertEmailContent.Format(
            item.Kind, item.SubjectId, item.Title, actorName, context.WebsiteUrl);
        await context.Session.SendAsync(new ApiEmailMessage(email, content.Subject, content.Body), cancellationToken);
    }

    private void LogDeliveryFailure(QueuedAlertEmail item, int attempt, Exception error)
    {
        if (attempt >= MaxAttempts)
        {
            logger.LogError(
                error,
                "Alert email {QueuedEmailId} (kind {AlertKind}) for member {MemberId} failed {Attempts} times and was dropped",
                item.Id, item.Kind, item.MemberId, attempt);
            return;
        }

        logger.LogWarning(
            error,
            "Alert email {QueuedEmailId} (kind {AlertKind}) for member {MemberId} failed (attempt {Attempts}/{MaxAttempts}); retrying in {Minutes} minutes",
            item.Id, item.Kind, item.MemberId, attempt, MaxAttempts, CalculateBackoffMinutes(attempt));
    }

    private sealed record BatchLookupContext(
        Dictionary<Guid, AlertEmailPreference> Preferences,
        Dictionary<Guid, string> AccountIds,
        Dictionary<Guid, string> ActorNames,
        EmailRecipients Recipients,
        IApiEmailSession Session,
        string WebsiteUrl);
}
