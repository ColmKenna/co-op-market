using System.Net;
using System.Net.Sockets;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Members;
using MimeKit;

namespace CoopMarket.Api.UnitTests;

public sealed class SmtpApiEmailSenderTests
{
    private static readonly ApiEmailOptions Options = new() { FromAddress = "hello@market.example" };

    [Fact]
    public async Task Should_SendAnEntireBatchOverOneConnection()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        CancellationToken token = limit.Token;
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var sender = new SmtpApiEmailSender(Microsoft.Extensions.Options.Options.Create(new ApiEmailOptions
        {
            Host = "127.0.0.1", Port = ((IPEndPoint)server.LocalEndpoint).Port,
            Security = ApiEmailSecurity.None, FromAddress = Options.FromAddress
        }));

        Task<int> received = ReceiveAsync();
        await using (IApiEmailSession session = sender.OpenSession())
        {
            for (int i = 0; i < 100; i++)
                await session.SendAsync(new ApiEmailMessage("bob@example.com", $"Alert {i}", "Hello"), token);
        }
        Assert.Equal(100, await received);

        async Task<int> ReceiveAsync()
        {
            using TcpClient client = await server.AcceptTcpClientAsync(token);
            await using NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream);
            await using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 localhost");
            int messages = 0;
            while (await reader.ReadLineAsync(token) is { } line)
            {
                if (line == "QUIT")
                {
                    await writer.WriteLineAsync("221 Bye");
                    break;
                }
                if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 Start mail");
                    while (await reader.ReadLineAsync(token) is { } body && body != ".")
                    {
                    }
                    messages++;
                }
                await writer.WriteLineAsync("250 OK");
            }
            return messages;
        }
    }

    [Fact]
    public async Task Should_LimitLookupsAndIsolateFailuresWithinTheBatch()
    {
        var accounts = new Accounts();
        string[] ids = [.. Enumerable.Range(1, 25).Select(n => $"member-{n}")];
        EmailRecipients results = await EmailRecipients.LoadAsync(accounts, [.. ids, .. ids], CancellationToken.None);

        Assert.Equal(ids.Length, accounts.Calls);
        Assert.Equal(8, accounts.Peak);
        Assert.Equal("member-1@example.com", results.EmailFor("member-1"));
        Assert.Throws<HttpRequestException>(() => results.EmailFor("member-2"));
    }

    private sealed class Accounts : IAccountDetails
    {
        private readonly TaskCompletionSource _overlap = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private int _active;
        public int Calls { get; private set; }
        public int Peak { get; private set; }

        public async Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                Calls++;
                Peak = Math.Max(Peak, ++_active);
                if (_active == 8)
                    _overlap.TrySetResult();
            }

            await _overlap.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            lock (_gate)
                _active--;
            if (accountId == "member-2")
                throw new HttpRequestException();
            return new AccountDetails(null, $"{accountId}@example.com", null, false, []);
        }
    }

    [Fact]
    public void Should_SendPlainText_When_NothingIsAttached()
    {
        using MimeMessage mail = SmtpApiEmailSender.Create(new ApiEmailMessage("bob@example.com", "Hi", "€5"), Options);
        Assert.Equal("€5", Assert.IsType<TextPart>(mail.Body).Text);
    }

    [Fact]
    public void Should_AttachAFile()
    {
        using MimeMessage mail = SmtpApiEmailSender.Create(
            new ApiEmailMessage("bob@example.com", "Hi", "€5", new ApiEmailAttachment("a.pdf", "application/pdf", [1, 2, 3])), Options);
        Assert.Equal("€5", mail.TextBody);
        var file = Assert.IsType<MimePart>(Assert.Single(mail.Attachments));
        Assert.Equal(("a.pdf", "application/pdf"), (file.FileName, file.ContentType.MimeType));
        using var content = new MemoryStream();
        file.Content!.DecodeTo(content);
        Assert.Equal([1, 2, 3], content.ToArray());
    }
}
