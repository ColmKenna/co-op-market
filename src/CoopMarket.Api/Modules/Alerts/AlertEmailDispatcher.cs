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

    public async Task SendWaitingAsync(CancellationToken cancellationToken)
    {
        if (!emailSender.IsConfigured)
            return;

        DateTimeOffset now = clock.GetUtcNow();
        List<QueuedAlertEmail> waiting = await db.EmailQueue
            .Where(item => item.DueAtUtc <= now)
            .OrderBy(item => item.DueAtUtc)
            .ThenBy(item => item.CreatedAtUtc)
            .ThenBy(item => item.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0)
            return;

        Guid[] recipientIds = [.. waiting.Select(item => item.MemberId).Distinct()];
        Guid[] nameIds = [.. waiting.Select(item => item.ActorId).OfType<Guid>().Distinct()];

        Dictionary<Guid, AlertEmailPreference> preferences = await db.EmailPreferences.AsNoTracking()
            .Where(preference => recipientIds.Contains(preference.MemberId))
            .ToDictionaryAsync(preference => preference.MemberId, cancellationToken);
        Dictionary<Guid, string> accountIds = await members.FindAccountIdsAsync(recipientIds, cancellationToken);
        Dictionary<Guid, string> actorNames = nameIds.Length > 0
            ? await members.FindNamesAsync(nameIds, cancellationToken)
            : [];

        var accountCache = new Dictionary<string, AccountDetails?>(StringComparer.Ordinal);
        string websiteUrl = emailOptions.Value.WebsiteUrl;

        foreach (QueuedAlertEmail item in waiting)
        {
            AlertEmailGroup? group = AlertEmailContent.GroupFor(item.Kind);
            if (group is { } optional &&
                preferences.TryGetValue(item.MemberId, out AlertEmailPreference? preference) &&
                !preference.IsEnabled(optional))
            {
                db.EmailQueue.Remove(item);
                continue;
            }

            if (!accountIds.TryGetValue(item.MemberId, out string? accountId))
            {
                // The member left or has no active profile anymore.
                db.EmailQueue.Remove(item);
                continue;
            }

            try
            {
                if (!accountCache.TryGetValue(accountId, out AccountDetails? details))
                {
                    details = await accountDetails.GetAsync(accountId, cancellationToken);
                    accountCache[accountId] = details;
                }

                if (string.IsNullOrWhiteSpace(details?.Email))
                {
                    db.EmailQueue.Remove(item);
                    continue;
                }

                string? actorName = item.ActorId is { } actor ? actorNames.GetValueOrDefault(actor) : null;
                AlertEmailContentData content = AlertEmailContent.Format(
                    item.Kind, item.SubjectId, item.Title, actorName, websiteUrl);
                await emailSender.SendAsync(new ApiEmailMessage(details.Email, content.Subject, content.Body), cancellationToken);
                db.EmailQueue.Remove(item);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                item.Attempts++;
                if (item.Attempts >= MaxAttempts)
                {
                    logger.LogError(
                        error,
                        "Alert email {QueuedEmailId} (kind {AlertKind}) for member {MemberId} failed {Attempts} times and was dropped",
                        item.Id, item.Kind, item.MemberId, item.Attempts);
                    db.EmailQueue.Remove(item);
                }
                else
                {
                    int backoffMinutes = Math.Min(60, 5 * item.Attempts);
                    item.DueAtUtc = now.AddMinutes(backoffMinutes);
                    logger.LogWarning(
                        error,
                        "Alert email {QueuedEmailId} (kind {AlertKind}) for member {MemberId} failed (attempt {Attempts}/{MaxAttempts}); retrying in {Minutes} minutes",
                        item.Id, item.Kind, item.MemberId, item.Attempts, MaxAttempts, backoffMinutes);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
