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
        await using IApiEmailSession session = OpenSession();
        await session.SendAsync(message, cancellationToken);
    }

    public IApiEmailSession OpenSession() => new Session(_options);

    private sealed class Session(ApiEmailOptions options) : IApiEmailSession
    {
        private SmtpClient? _client;

        public async Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken)
        {
            if (!options.IsConfigured)
                throw new InvalidOperationException("Email:Host is not configured.");

            using MimeMessage mail = Create(message, options);
            try
            {
                if (_client is not { IsConnected: true })
                {
                    _client?.Dispose();
                    _client = new SmtpClient { Timeout = ClientTimeoutMilliseconds };
                    await _client.ConnectAsync(options.Host!, options.Port, (SecureSocketOptions)options.Security, cancellationToken);
                    if (!string.IsNullOrEmpty(options.Username))
                        await _client.AuthenticateAsync(options.Username, options.Password!, cancellationToken);
                }

                await _client.SendAsync(new SmtpSendRequest(mail), cancellationToken);
            }
            catch
            {
                // A failed send may already have reached the server. Let the queue schedule the retry.
                _client?.Dispose();
                _client = null;
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            using SmtpClient? client = _client;
            _client = null;
            if (client is not { IsConnected: true })
                return;

            using var timeout = new CancellationTokenSource(ClientTimeoutMilliseconds);
            try
            {
                await client.DisconnectAsync(quit: true, timeout.Token);
            }
            catch (Exception error) when (error is IOException or MailKit.ProtocolException or OperationCanceledException)
            {
                // A failed QUIT does not undo an accepted message.
            }
        }
    }

    internal static MimeMessage Create(ApiEmailMessage message, ApiEmailOptions options)
    {
        var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(options.FromName, options.FromAddress!));
        mail.To.Add(new MailboxAddress(null, message.To));
        mail.Subject = message.Subject;
        var body = new BodyBuilder { TextBody = message.Body };
        if (message.Attachment is { } attachment)
            body.Attachments.Add(attachment.FileName, attachment.Content, ContentType.Parse(attachment.ContentType));
        mail.Body = body.ToMessageBody();
        return mail;
    }
}
