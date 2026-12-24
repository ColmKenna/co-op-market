using System.Security.Cryptography.X509Certificates;
using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Services.Validation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace CoopMarket.Configuration;

internal static class PlatformConfigurationExtensions
{
    internal static bool IsDevelopmentOrTesting(this IHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment("Testing");

    internal static WebApplicationBuilder AddPlatformConfiguration(this WebApplicationBuilder builder)
    {
        builder.AddSqlServerDbContext<ApplicationDbContext>("IdentityDb");

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHttpContextAccessor();

        IDataProtectionBuilder dataProtection = builder.Services
            .AddDataProtection()
            .SetApplicationName("CoopMarket")
            .PersistKeysToDbContext<ApplicationDbContext>();

        bool isDevelopmentOrTesting = builder.Environment.IsDevelopmentOrTesting();

        if (!isDevelopmentOrTesting)
        {
            X509Certificate2 certificate = Pkcs12CertificateLoader.LoadFromConfiguration(
                builder.Configuration,
                "DataProtection:CertificatePath",
                "DataProtection:CertificatePassword",
                builder.Environment.ContentRootPath,
                "Data Protection certificate");
            dataProtection.ProtectKeysWithCertificate(certificate);
        }

        builder.Services.AddOptions<AdminConsoleOptions>()
            .Bind(builder.Configuration.GetSection("AdminConsole"))
            .Validate(
                options => options.DefaultPageSize is >= AdminConsoleOptions.MinPageSize and <= AdminConsoleOptions.MaxPageSize,
                $"AdminConsole:DefaultPageSize must be between {AdminConsoleOptions.MinPageSize} and {AdminConsoleOptions.MaxPageSize}.")
            .ValidateOnStart();

        builder.Services.AddOptions<IdentityServerCachingOptions>()
            .Bind(builder.Configuration.GetSection(IdentityServerCachingOptions.SectionName))
            .Validate(
                options => options.IsValid,
                "IdentityServer:Caching expiration settings must all be greater than zero seconds.")
            .ValidateOnStart();

        builder.Services.AddOptions<BackChannelLogoutOptions>()
            .Bind(builder.Configuration.GetSection(BackChannelLogoutOptions.SectionName))
            .Validate(
                options => options.IsTimeoutValid,
                $"IdentityServer:BackChannelLogout:TimeoutSeconds must be between {BackChannelLogoutOptions.MinTimeoutSeconds} and {BackChannelLogoutOptions.MaxTimeoutSeconds}.")
            .Validate(
                options => options.IsMaxConcurrencyValid,
                $"IdentityServer:BackChannelLogout:MaxConcurrency must be between {BackChannelLogoutOptions.MinMaxConcurrency} and {BackChannelLogoutOptions.MaxMaxConcurrency}.")
            .ValidateOnStart();

        BackChannelLogoutOptions backChannelLogoutOptions = builder.Configuration
            .GetSection(BackChannelLogoutOptions.SectionName)
            .Get<BackChannelLogoutOptions>() ?? new BackChannelLogoutOptions();

        BackChannelLogoutPolicy backChannelLogoutPolicy =
            BackChannelLogoutPolicy.Create(isDevelopmentOrTesting, backChannelLogoutOptions);
        builder.Services.AddSingleton(backChannelLogoutPolicy);

        builder.Services.AddOptions<EmailOptions>()
            .Bind(builder.Configuration.GetSection(EmailOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddOptions<AccountOptions>()
            .Bind(builder.Configuration.GetSection(AccountOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate<IOptions<EmailOptions>>(
                (accounts, email) => !accounts.AllowRegistration || email.Value.IsConfigured,
                "Accounts:AllowRegistration needs an email server. Set Email:Host and Email:FromAddress.")
            .Validate(
                accounts => !accounts.AllowRegistration || isDevelopmentOrTesting || !PrivacyNotice.IsDraft,
                "Accounts:AllowRegistration needs an approved privacy notice. Finish Pages/Shared/_PrivacyNotice.cshtml, " +
                "then remove '-draft' from PrivacyNotice.Version.")
            .ValidateOnStart();

        builder.Services.AddSingleton<IEmailTransport, SmtpEmailTransport>();
        builder.Services.AddSingleton<EmailDeliveryService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailDeliveryService>());
        builder.Services.AddSingleton<AccountEmailSender>();

        return builder;
    }
}
