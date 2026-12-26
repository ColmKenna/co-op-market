using CoopMarket.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CoopMarket.Email;

/// <summary>Writes the account emails and queues them for delivery.</summary>
public sealed class AccountEmailSender(
    EmailDeliveryService delivery,
    IMemoryCache cache,
    IOptions<AccountOptions> options)
{
    /// <summary>The shortest time between two emails of one kind to one address.</summary>
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);

    private readonly Lock _cooldownLock = new();
    private readonly string _application = options.Value.ApplicationName;

    /// <summary>
    ///     Asks for the link only if the email will be sent. Making a new link can cancel the earlier one,
    ///     which must keep working when no email replaces it.
    /// </summary>
    public async Task SendConfirmationAsync(string email, Func<Task<string>> createLink)
    {
        string subject = $"Confirm your email address for {_application}";
        if (!TryStartCooldown(email, subject))
            return;

        string link = await createLink();
        delivery.Enqueue(new EmailMessage(
            email,
            subject,
            $"""
             Someone used this address to create a {_application} account. If it was you, confirm the address here:

             {link}

             The link works for 24 hours. If it was not you, ignore this email. The account cannot be used until the address is confirmed.
             """));
    }

    public void SendAlreadyRegistered(string email, string signInLink, string forgotPasswordLink) => Send(
        email,
        $"You already have a {_application} account",
        $"""
         Someone tried to create a {_application} account with this address, but one already exists.

         Sign in: {signInLink}
         If you forgot your password, or never confirmed your address: {forgotPasswordLink}

         If it was not you, ignore this email. Nothing has changed.
         """);

    public void SendPasswordReset(string email, string link) => Send(
        email,
        $"Reset your {_application} password",
        $"""
         Someone asked to reset the password for your {_application} account. Choose a new password here:

         {link}

         If it was not you, ignore this email. Your password has not changed.
         """);

    public void SendSignInPaused(string email, string forgotPasswordLink) => Send(
        email,
        $"Sign-in to your {_application} account is paused",
        $"""
         Someone entered a wrong password or code for your {_application} account 5 times, so nobody can sign in to it for 15 minutes.

         If it was you, wait, or choose a new password now: {forgotPasswordLink}

         If it was not you, your password still protects the account. Choose a new one if you use it anywhere else.
         """);

    public async Task SendEmailChangeConfirmationAsync(string newEmail, Func<Task<string>> createLink)
    {
        string subject = $"Confirm your new email address for {_application}";
        if (!TryStartCooldown(newEmail, subject))
            return;

        string link = await createLink();
        delivery.Enqueue(new EmailMessage(
            newEmail,
            subject,
            $"""
             Someone asked to change the email address on a {_application} account to this address. If it was you, confirm the change here:

             {link}

             The link works for 24 hours. If it was not you, ignore this email and nothing will change.
             """));
    }

    public void SendEmailChangedNotice(string oldEmail) => Send(
        oldEmail,
        $"Your email address for {_application} was changed",
        $"""
         The email address on your {_application} account was changed to a new address, and your existing sessions were signed out.

         If you made this change, you can ignore this email. If it was not you, contact support immediately.
         """);

    public void SendPasswordChangedNotice(string email, string forgotPasswordLink) => Send(
        email,
        $"Your {_application} password was changed",
        $"""
         The password for your {_application} account was changed.

         If it was you, you can ignore this email. If it was not you, reset your password right away: {forgotPasswordLink}
         """);

    private void Send(string email, string subject, string body)
    {
        if (TryStartCooldown(email, subject))
            delivery.Enqueue(new EmailMessage(email, subject, body));
    }

    /// <summary>Stops the public forms from being used to flood someone's inbox.</summary>
    private bool TryStartCooldown(string email, string subject)
    {
        var key = (nameof(AccountEmailSender), subject, email.ToUpperInvariant());
        lock (_cooldownLock)
        {
            if (cache.TryGetValue(key, out _))
                return false;

            cache.Set(key, true, Cooldown);
            return true;
        }
    }
}
