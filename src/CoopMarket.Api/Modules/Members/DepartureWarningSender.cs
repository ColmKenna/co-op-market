using System.Globalization;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Formats and delivers 14-day pre-deletion warning emails for paused accounts.</summary>
internal sealed class DepartureWarningSender(
    MembersDbContext db,
    IAccountDetails accountDetails,
    IApiEmailSender emailSender,
    IOptions<ApiEmailOptions> emailOptions,
    TimeProvider clock,
    ILogger<DepartureWarningSender> logger)
{
    /// <summary>How long to wait when a warning isn't known to be sent. By then, no copy of the API is still sending it.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    public bool IsConfigured => emailSender.IsConfigured;

    public static ApiEmailMessage FormatMessage(string recipientEmail, DateTimeOffset deleteAtUtc, string websiteUrl)
    {
        string deleteDate = Ireland.At(deleteAtUtc).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        string trimmedWebsiteUrl = websiteUrl.TrimEnd('/');
        return new ApiEmailMessage(
            recipientEmail,
            "Your paused coop-market account will be deleted soon",
            $"""
             Your coop-market account is paused and will be permanently deleted on {deleteDate}.

             If you want to keep your account, sign in at {trimmedWebsiteUrl} and choose Reopen before that date.

             If you do nothing, your account and personal data will be permanently deleted on {deleteDate}.
             """);
    }

    public async Task SendWarningsAsync(IReadOnlyList<Departure> warnings, CancellationToken cancellationToken)
    {
        EmailRecipients recipients = await EmailRecipients.LoadAsync(
            accountDetails, warnings.Select(item => item.AccountId), cancellationToken);
        await using IApiEmailSession session = emailSender.OpenSession();
        foreach (Departure departure in warnings)
            await SendWarningAsync(departure, recipients, session, cancellationToken);
    }

    private async Task SendWarningAsync(
        Departure departure, EmailRecipients recipients, IApiEmailSession session, CancellationToken cancellationToken)
    {
        IQueryable<Departure> paused = db.Departures.ActivePauses()
            .Where(row => row.AccountId == departure.AccountId && row.WarningSentAtUtc == null);
        try
        {
            // Counted from this moment, because the emails before this one may have taken minutes.
            DateTimeOffset retryAt = clock.GetUtcNow() + RetryAfter;
            // Another copy of the API may have read the same departure. Whoever changes the time first sends the warning.
            if (await paused.Where(row => row.NextWarningAtUtc == departure.NextWarningAtUtc).ExecuteUpdateAsync(
                    update => update.SetProperty(row => row.NextWarningAtUtc, retryAt), cancellationToken) == 0)
                return;

            string? email = recipients.EmailFor(departure.AccountId);
            if (!string.IsNullOrWhiteSpace(email))
                await session.SendAsync(
                    FormatMessage(email, departure.DeleteAtUtc!.Value, emailOptions.Value.WebsiteUrl),
                    cancellationToken);

            DateTimeOffset sentAt = clock.GetUtcNow();
            // Even when the API is stopping: a warning that was sent and isn't marked would be sent again.
            await paused.ExecuteUpdateAsync(
                update => update.SetProperty(row => row.WarningSentAtUtc, sentAt), CancellationToken.None);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                error, "Pre-deletion warning email for account {AccountId} failed and will be retried", departure.AccountId);
        }
    }
}
