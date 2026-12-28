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
    ILogger<DepartureWarningSender> logger)
{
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

    public async Task SendWarningAsync(Departure departure, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            AccountDetails details = await accountDetails.GetAsync(departure.AccountId, cancellationToken);
            if (!string.IsNullOrWhiteSpace(details.Email))
                await emailSender.SendAsync(
                    FormatMessage(details.Email, departure.DeleteAtUtc!.Value, emailOptions.Value.WebsiteUrl),
                    cancellationToken);

            await db.Departures
                .Where(row => row.AccountId == departure.AccountId
                              && row.WarningSentAtUtc == null
                              && row.FinishedAtUtc == null)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.WarningSentAtUtc, now), cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                error, "Pre-deletion warning email for account {AccountId} failed and will be retried", departure.AccountId);
        }
    }
}
