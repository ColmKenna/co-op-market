using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace CoopMarket.Api.Email;

internal sealed class SmtpApiEmailSender(IOptions<ApiEmailOptions> options) : IApiEmailSender
{
    private const int ClientTimeoutMilliseconds = 15_000;

    private readonly ApiEmailOptions _options = options.Value;

    public bool IsConfigured => _options.IsConfigured;

    public async Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Email:Host is not configured.");

        using var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress!));
        mail.To.Add(new MailboxAddress(null, message.To));
        mail.Subject = message.Subject;
        mail.Body = new TextPart("plain") { Text = message.Body };

        using var client = new SmtpClient { Timeout = ClientTimeoutMilliseconds };
        await client.ConnectAsync(_options.Host!, _options.Port, (SecureSocketOptions)_options.Security, cancellationToken);
        if (!string.IsNullOrEmpty(_options.Username))
            await client.AuthenticateAsync(_options.Username, _options.Password!, cancellationToken);

        await client.SendAsync(new SmtpSendRequest(mail), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }
}
