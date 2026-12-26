namespace CoopMarket.Api.Email;

internal sealed record ApiEmailMessage(string To, string Subject, string Body);
