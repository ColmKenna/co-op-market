using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CoopMarket.Configuration;
using CoopMarket.Email;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Admin.UnitTests.Accounts;

public sealed class EmailDeliveryTests
{
    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(2, 3, true)]
    [InlineData(5, 3, false)]
    public async Task Should_RetryThenContinueWithNextEmail_When_ServerFails(
        int failures, int expectedAttempts, bool isDelivered)
    {
        var transport = new StubTransport { FailuresBeforeSuccess = failures };
        using var delivery = CreateDelivery(transport);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("first@example.com", "First", ""));
        await transport.WaitForAttemptsAsync(expectedAttempts);
        transport.FailuresBeforeSuccess = 0;
        delivery.Enqueue(new EmailMessage("second@example.com", "Second", ""));
        await transport.WaitForAttemptsAsync(expectedAttempts + 1);

        Assert.Equal(isDelivered ? ["First", "Second"] : ["Second"], transport.Delivered.Select(m => m.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_SendOncePerKindAndAddress_When_RequestedRepeatedly()
    {
        var transport = new StubTransport();
        using var delivery = CreateDelivery(transport);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var emails = new AccountEmailSender(delivery, cache, Options.Create(new AccountOptions { ApplicationName = "Contoso" }));
        await delivery.StartAsync(CancellationToken.None);

        emails.SendPasswordReset("a@example.com", "https://one");
        emails.SendPasswordReset("A@EXAMPLE.COM", "https://two");
        await emails.SendConfirmationAsync("a@example.com", () => Task.FromResult("https://three"));
        emails.SendPasswordReset("b@example.com", "https://four");
        await transport.WaitForAttemptsAsync(3);

        EmailMessage[] delivered = [.. transport.Delivered];
        Assert.Equal(
            ["a@example.com", "a@example.com", "b@example.com"],
            delivered.Select(m => m.To).OrderBy(address => address, StringComparer.Ordinal));
        Assert.Contains(delivered, m => m.To == "a@example.com" && m.Body.Contains("https://one", StringComparison.Ordinal));
        Assert.DoesNotContain(delivered, m => m.Body.Contains("https://two", StringComparison.Ordinal));
        Assert.All(delivered, message => Assert.Contains("Contoso", message.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_MakeOneLink_When_ConfirmationIsRequestedAtTheSameTime()
    {
        using var delivery = CreateDelivery(new StubTransport());
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var emails = new AccountEmailSender(delivery, cache, Options.Create(new AccountOptions { ApplicationName = "Contoso" }));
        int links = 0;

        // Making a second link would cancel the one that was sent.
        await Parallel.ForAsync(0, 50, async (_, _) => await emails.SendConfirmationAsync(
            "a@example.com", () => Task.FromResult($"https://{Interlocked.Increment(ref links)}")));

        Assert.Equal(1, links);
    }

    [Fact]
    public async Task Should_DeliverHealthyEmailImmediately_When_EarlierEmailWaitsForRetry()
    {
        var timeProvider = new TrackingFakeTimeProvider();
        var failingAttempts = 0;
        var healthyDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failingDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var transport = new DelegateTransport((message, _) =>
        {
            if (message.Subject == "Failing")
            {
                if (Interlocked.Increment(ref failingAttempts) == 1)
                    throw new IOException("Transient failure");

                failingDelivered.TrySetResult();
                return Task.CompletedTask;
            }

            healthyDelivered.TrySetResult();
            return Task.CompletedTask;
        });

        using var delivery = new EmailDeliveryService(transport, timeProvider, NullLogger<EmailDeliveryService>.Instance);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("fail@example.com", "Failing", ""));
        TimeSpan retryDelay = await timeProvider.WaitForNextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), retryDelay);

        delivery.Enqueue(new EmailMessage("ok@example.com", "Healthy", ""));
        await healthyDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref failingAttempts));
        Assert.False(failingDelivered.Task.IsCompleted);

        timeProvider.Advance(TimeSpan.FromSeconds(5));
        await failingDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, Volatile.Read(ref failingAttempts));

        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_BoundConcurrentDeliveriesToFour_When_ManyEmailsAreQueued()
    {
        const int totalMessages = 12;
        int active = 0;
        int maxActive = 0;
        int completed = 0;
        var reachedFour = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var transport = new DelegateTransport(async (_, ct) =>
        {
            int current = Interlocked.Increment(ref active);
            UpdateMax(ref maxActive, current);
            if (current == 4)
                reachedFour.TrySetResult();

            try
            {
                await releaseGate.Task.WaitAsync(ct);
            }
            finally
            {
                Interlocked.Decrement(ref active);
                if (Interlocked.Increment(ref completed) == totalMessages)
                    allDone.TrySetResult();
            }
        });

        using var delivery = CreateDelivery(transport);
        await delivery.StartAsync(CancellationToken.None);

        for (int i = 0; i < totalMessages; i++)
            delivery.Enqueue(new EmailMessage($"user{i}@example.com", $"Msg {i}", ""));

        await reachedFour.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.Equal(4, Volatile.Read(ref maxActive));

        releaseGate.TrySetResult();
        await allDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(4, Volatile.Read(ref maxActive));

        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_RetryThreeTimesWithBackoffAndStop_When_ServerKeepsFailing()
    {
        var timeProvider = new TrackingFakeTimeProvider();
        var transport = new StubTransport { FailuresBeforeSuccess = 10 };
        using var delivery = new EmailDeliveryService(transport, timeProvider, NullLogger<EmailDeliveryService>.Instance);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("fail@example.com", "AlwaysFails", ""));
        Assert.Equal(TimeSpan.FromSeconds(5), await timeProvider.WaitForNextTimerAsync());
        Assert.Equal(1, transport.Attempts);

        timeProvider.Advance(TimeSpan.FromSeconds(4));
        await Task.Delay(25);
        Assert.Equal(1, transport.Attempts);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(10), await timeProvider.WaitForNextTimerAsync());
        Assert.Equal(2, transport.Attempts);

        timeProvider.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(25);
        Assert.Equal(2, transport.Attempts);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        await transport.WaitForAttemptsAsync(3);

        timeProvider.Advance(TimeSpan.FromSeconds(60));
        await Task.Delay(25);
        Assert.Equal(3, transport.Attempts);
        Assert.Empty(transport.Delivered);

        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_CancelPendingRetriesPromptly_When_ServiceStops()
    {
        var transport = new StubTransport { FailuresBeforeSuccess = 10 };
        using var delivery = new EmailDeliveryService(transport, TimeProvider.System, NullLogger<EmailDeliveryService>.Instance);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("fail@example.com", "PendingRetry", ""));
        await transport.WaitForAttemptsAsync(1);

        await delivery.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, transport.Attempts);
    }

    [Fact]
    public async Task Should_ReuseSmtpConnection_AndCloseOnDispose_When_SendingWithinIdleWindow()
    {
        await using var server = new FakeSmtpServer();
        var timeProvider = new FakeTimeProvider();
        await using var transport = CreateSmtpTransport(server.Port, timeProvider);

        for (int i = 0; i < 3; i++)
            await transport.SendAsync(new EmailMessage($"u{i}@example.com", $"Subject {i}", "Body"), CancellationToken.None);

        Assert.Equal(3, server.ReceivedMessages);
        Assert.Equal(1, server.ConnectionsAccepted);

        await transport.DisposeAsync();
        await server.WaitForQuitCountAsync(1);
    }

    [Fact]
    public async Task Should_ReconnectSmtpClient_When_IdleConnectionExpires()
    {
        await using var server = new FakeSmtpServer();
        var timeProvider = new FakeTimeProvider();
        await using var transport = CreateSmtpTransport(server.Port, timeProvider);

        await transport.SendAsync(new EmailMessage("a@example.com", "First", "Body"), CancellationToken.None);
        Assert.Equal(1, server.ConnectionsAccepted);

        timeProvider.Advance(TimeSpan.FromMinutes(2));

        await transport.SendAsync(new EmailMessage("b@example.com", "Second", "Body"), CancellationToken.None);
        Assert.Equal(2, server.ConnectionsAccepted);
        Assert.Equal(2, server.ReceivedMessages);
    }

    [Fact]
    public async Task Should_DiscardFaultedSmtpClient_AndUseFreshConnectionOnNextSend()
    {
        await using var server = new FakeSmtpServer { FailNextDataCommands = 1 };
        var timeProvider = new FakeTimeProvider();
        await using var transport = CreateSmtpTransport(server.Port, timeProvider);

        await Assert.ThrowsAsync<SmtpCommandException>(() =>
            transport.SendAsync(new EmailMessage("a@example.com", "First", "Body"), CancellationToken.None));

        await transport.SendAsync(new EmailMessage("b@example.com", "Second", "Body"), CancellationToken.None);

        Assert.Equal(2, server.ConnectionsAccepted);
        Assert.Equal(1, server.ReceivedMessages);
    }

    private static EmailDeliveryService CreateDelivery(IEmailTransport transport) =>
        new(transport, new InstantTimeProvider(), NullLogger<EmailDeliveryService>.Instance);

    private static SmtpEmailTransport CreateSmtpTransport(int port, TimeProvider timeProvider) =>
        new(
            Options.Create(new EmailOptions
            {
                Host = IPAddress.Loopback.ToString(),
                Port = port,
                Security = EmailSecurity.None,
                FromAddress = "noreply@example.com"
            }),
            Options.Create(new AccountOptions { ApplicationName = "Contoso" }),
            timeProvider);

    private static void UpdateMax(ref int target, int candidate)
    {
        int current;
        while (candidate > (current = Volatile.Read(ref target)))
            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
                return;
    }

    private sealed class StubTransport : IEmailTransport
    {
        private readonly SemaphoreSlim _attempted = new(0);
        private int _attempts;

        public int FailuresBeforeSuccess { get; set; }
        public int Attempts => Volatile.Read(ref _attempts);
        public ConcurrentQueue<EmailMessage> Delivered { get; } = new();

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            bool isFailure = Interlocked.Increment(ref _attempts) <= FailuresBeforeSuccess;
            if (!isFailure)
                Delivered.Enqueue(message);
            _attempted.Release();
            return isFailure ? throw new IOException("The server is unavailable.") : Task.CompletedTask;
        }

        public async Task WaitForAttemptsAsync(int total)
        {
            while (Volatile.Read(ref _attempts) < total)
                Assert.True(await _attempted.WaitAsync(TimeSpan.FromSeconds(10)), "No further attempt was made.");
        }
    }

    private sealed class DelegateTransport(Func<EmailMessage, CancellationToken, Task> handler) : IEmailTransport
    {
        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken) =>
            handler(message, cancellationToken);
    }

    /// <summary>Runs retry delays at once.</summary>
    private sealed class InstantTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    private sealed class TrackingFakeTimeProvider : FakeTimeProvider
    {
        private readonly ConcurrentQueue<TimeSpan> _dueTimes = new();
        private readonly SemaphoreSlim _timerCreated = new(0);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            _dueTimes.Enqueue(dueTime);
            _timerCreated.Release();
            return timer;
        }

        public async Task<TimeSpan> WaitForNextTimerAsync()
        {
            Assert.True(await _timerCreated.WaitAsync(TimeSpan.FromSeconds(5)), "Expected a retry timer to be scheduled.");
            Assert.True(_dueTimes.TryDequeue(out TimeSpan dueTime));
            return dueTime;
        }
    }

    /// <summary>Minimal loopback SMTP server for verifying real MailKit client pooling and disposal.</summary>
    private sealed class FakeSmtpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly SemaphoreSlim _quitSignal = new(0);
        private int _connectionsAccepted;
        private int _receivedMessages;
        private int _quitCount;
        private int _failNextDataCommands;

        public FakeSmtpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = AcceptLoopAsync();
        }

        public int Port { get; }
        public int ConnectionsAccepted => Volatile.Read(ref _connectionsAccepted);
        public int ReceivedMessages => Volatile.Read(ref _receivedMessages);

        public int FailNextDataCommands
        {
            get => Volatile.Read(ref _failNextDataCommands);
            set => Volatile.Write(ref _failNextDataCommands, value);
        }

        public async Task WaitForQuitCountAsync(int expected)
        {
            while (Volatile.Read(ref _quitCount) < expected)
                Assert.True(await _quitSignal.WaitAsync(TimeSpan.FromSeconds(5)), "Expected QUIT command was not received.");
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener.Stop();
            try
            {
                await _acceptLoop;
            }
            catch
            {
            }

            _cts.Dispose();
            _quitSignal.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }

                Interlocked.Increment(ref _connectionsAccepted);
                _ = HandleClientAsync(client);
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                await using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                await using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

                try
                {
                    await writer.WriteLineAsync("220 localhost ESMTP");
                    while (await reader.ReadLineAsync(_cts.Token) is { } line)
                    {
                        if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase)
                            || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                        {
                            await writer.WriteLineAsync("250-localhost");
                            await writer.WriteLineAsync("250 OK");
                        }
                        else if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase)
                            || line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase)
                            || line.StartsWith("RSET", StringComparison.OrdinalIgnoreCase)
                            || line.StartsWith("NOOP", StringComparison.OrdinalIgnoreCase))
                        {
                            await writer.WriteLineAsync("250 OK");
                        }
                        else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                        {
                            if (Interlocked.Decrement(ref _failNextDataCommands) >= 0)
                            {
                                await writer.WriteLineAsync("451 Temporary local problem");
                                continue;
                            }

                            await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                            while (await reader.ReadLineAsync(_cts.Token) is { } dataLine && dataLine != ".")
                            {
                            }

                            Interlocked.Increment(ref _receivedMessages);
                            await writer.WriteLineAsync("250 OK");
                        }
                        else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                        {
                            await writer.WriteLineAsync("221 Bye");
                            Interlocked.Increment(ref _quitCount);
                            _quitSignal.Release();
                            break;
                        }
                        else
                        {
                            await writer.WriteLineAsync("250 OK");
                        }
                    }
                }
                catch
                {
                }
            }
        }
    }
}
