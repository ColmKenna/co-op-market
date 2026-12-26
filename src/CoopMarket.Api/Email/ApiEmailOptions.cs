using System.ComponentModel.DataAnnotations;
using MailKit.Security;

namespace CoopMarket.Api.Email;

/// <summary>SMTP settings for emails sent by the API. Emails are skipped when <see cref="Host" /> is empty.</summary>
internal sealed class ApiEmailOptions : IValidatableObject
{
    public const string SectionName = "Email";

    public string? Host { get; set; }

    [Range(1, 65535)] public int Port { get; set; } = 587;

    public ApiEmailSecurity Security { get; set; } = ApiEmailSecurity.StartTls;

    public string? Username { get; set; }
    public string? Password { get; set; }

    [EmailAddress] public string? FromAddress { get; set; }

    public string FromName { get; set; } = "coop-market";

    public string WebsiteUrl { get; set; } = "https://localhost:7203";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsConfigured)
            yield break;

        if (string.IsNullOrWhiteSpace(FromAddress))
            yield return new ValidationResult("Email:FromAddress is required when Email:Host is set.");

        if (!string.IsNullOrEmpty(Username) && string.IsNullOrEmpty(Password))
            yield return new ValidationResult("Email:Password is required when Email:Username is set.");

        if (!string.IsNullOrEmpty(Username) && Security == ApiEmailSecurity.None)
            yield return new ValidationResult(
                "Email:Security must be StartTls or Tls when Email:Username is set, so the password is encrypted.");
    }
}

internal enum ApiEmailSecurity
{
    StartTls = SecureSocketOptions.StartTls,
    Tls = SecureSocketOptions.SslOnConnect,
    None = SecureSocketOptions.None
}
