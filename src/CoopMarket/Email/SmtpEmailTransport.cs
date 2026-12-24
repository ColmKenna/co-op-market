using System.Collections.Concurrent;
using CoopMarket.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace CoopMarket.Email;

public sealed class SmtpEmailTransport(
    IOptions<EmailOptions> emailOptions,
    IOptions<AccountOptions> accountOptions,
    TimeProvider? timeProvider = null) : IEmailTransport, IAsyncDisposable
{
    private const int MaxPoolSize = 4;
    private const int ClientTimeoutMilliseconds = 15_000;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(2);

    // Startup validation makes sure the values used below are set.
    private readonly EmailOptions _options = emailOptions.Value;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _poolSlots = new(MaxPoolSize, MaxPoolSize);
    private readonly ConcurrentStack<PooledClient> _idleClients = new();
    private int _disposed;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        using var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(accountOptions.Value.ApplicationName, _options.FromAddress!));
        mail.To.Add(new MailboxAddress(null, message.To));
        mail.Subject = message.Subject;
        mail.Body = new TextPart("plain") { Text = message.Body };

        await _poolSlots.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            SmtpClient client = await RentClientAsync(cancellationToken);
            try
            {
                await client.SendAsync(new SmtpSendRequest(mail), cancellationToken);
            }
            catch
            {
                client.Dispose();
                throw;
            }

            await ReturnOrDisposeClientAsync(client);
        }
        finally
        {
            try
            {
                _poolSlots.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await DrainIdleClientsAsync();
        _poolSlots.Dispose();
    }

    private async Task<SmtpClient> RentClientAsync(CancellationToken cancellationToken)
    {
        while (_idleClients.TryPop(out PooledClient? entry))
        {
            if (IsReusable(entry))
                return entry.Client;

            await DisposeClientAsync(entry.Client);
        }

        var client = new SmtpClient { Timeout = ClientTimeoutMilliseconds };
        try
        {
            await client.ConnectAsync(_options.Host!, _options.Port, (SecureSocketOptions)_options.Security, cancellationToken);
            if (!string.IsNullOrEmpty(_options.Username))
                await client.AuthenticateAsync(_options.Username, _options.Password!, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private bool IsReusable(PooledClient entry) =>
        _timeProvider.GetElapsedTime(entry.LastUsedTimestamp) < IdleTimeout
        && entry.Client.IsConnected
        && (string.IsNullOrEmpty(_options.Username) || entry.Client.IsAuthenticated);

    private async Task ReturnOrDisposeClientAsync(SmtpClient client)
    {
        if (Volatile.Read(ref _disposed) != 0 || !client.IsConnected)
        {
            await DisposeClientAsync(client);
            return;
        }

        _idleClients.Push(new PooledClient(client, _timeProvider.GetTimestamp()));

        if (Volatile.Read(ref _disposed) != 0)
            await DrainIdleClientsAsync();
    }

    private async Task DrainIdleClientsAsync()
    {
        while (_idleClients.TryPop(out PooledClient? entry))
            await DisposeClientAsync(entry.Client);
    }

    private static async Task DisposeClientAsync(SmtpClient client)
    {
        try
        {
            if (client.IsConnected)
            {
                using var cts = new CancellationTokenSource(DisconnectTimeout);
                await client.DisconnectAsync(quit: true, cts.Token);
            }
        }
        catch
        {
            // Best-effort disconnect when closing an idle, expired, or shutting-down connection.
        }
        finally
        {
            client.Dispose();
        }
    }

    private sealed record PooledClient(SmtpClient Client, long LastUsedTimestamp);
}
