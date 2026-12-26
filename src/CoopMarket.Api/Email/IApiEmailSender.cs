namespace CoopMarket.Api.Email;

internal interface IApiEmailSender
{
    bool IsConfigured { get; }
    Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken);
}
