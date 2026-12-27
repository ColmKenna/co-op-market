namespace CoopMarket.Api.Email;

internal sealed record ApiEmailMessage(string To, string Subject, string Body, ApiEmailAttachment? Attachment = null);

internal sealed record ApiEmailAttachment(string FileName, string ContentType, byte[] Content);
