namespace CoopMarket.Api.Email;

internal interface IApiEmailSender
{
    bool IsConfigured { get; }
    Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken);

    /// <summary>One batch, sent sequentially. Transports without a reusable connection can send individually.</summary>
    IApiEmailSession OpenSession() => new DirectSession(this);

    private sealed class DirectSession(IApiEmailSender sender) : IApiEmailSession
    {
        public Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken) =>
            sender.SendAsync(message, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal interface IApiEmailSession : IAsyncDisposable
{
    Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken);
}
