using System.Security.Cryptography.X509Certificates;
using CoopMarket.Accounts;
using CoopMarket.Data;
using CoopMarket.Security;
using CoopMarket.Services.Validation;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoopMarket.Configuration;

internal static class IdentityServerConfigurationExtensions
{
    internal static WebApplicationBuilder AddCoopMarketIdentityServer(this WebApplicationBuilder builder)
    {
        bool isDevelopmentOrTesting = builder.Environment.IsDevelopmentOrTesting();

        IdentityServerCachingOptions cachingOptions = builder.Configuration
            .GetSection(IdentityServerCachingOptions.SectionName)
            .Get<IdentityServerCachingOptions>() ?? new IdentityServerCachingOptions();

        BackChannelLogoutOptions backChannelLogoutOptions = builder.Configuration
            .GetSection(BackChannelLogoutOptions.SectionName)
            .Get<BackChannelLogoutOptions>() ?? new BackChannelLogoutOptions();

        BackChannelLogoutPolicy backChannelLogoutPolicy =
            BackChannelLogoutPolicy.Create(isDevelopmentOrTesting, backChannelLogoutOptions);

        // Read eagerly so a missing value stops the host here, naming the key, rather than surfacing
        // later as a connection failure against some other server. EF tooling does not need these:
        // the design-time factories under Data/Factories supply their own connection strings.
        string configurationStoreConnectionString = builder.Configuration.Required("ConnectionStrings:IdentityConfigDb");
        string operationalStoreConnectionString = builder.Configuration.Required("ConnectionStrings:IdentityOperationalDb");

        string? configuredIssuerUri = builder.Configuration[HostSecurityConfiguration.IssuerUriKey];
        string? issuerUri = HostSecurityConfiguration.ValidateIssuerUri(configuredIssuerUri, requireHttps: false);

        IIdentityServerBuilder isBuilder = builder.Services
            .AddIdentityServer(options =>
            {
                if (issuerUri is not null)
                    options.IssuerUri = issuerUri;

                // Where a refused sign-in request ends up. The default is a page this site doesn't have.
                options.UserInteraction.ErrorUrl = "/Error";

                // Lets an application send a visitor straight to registration, with prompt=create.
                options.UserInteraction.CreateAccountUrl = "/Account/Register";

                options.EmitStaticAudienceClaim = true;
                options.Events.RaiseSuccessEvents = true;
                options.Events.RaiseFailureEvents = true;
                options.Events.RaiseInformationEvents = true;

                // Stated explicitly from IdentityServer:Caching rather than inherited from Duende's
                // SDK defaults. Admin mutations evict affected entries immediately after commit; these
                // TTLs bound staleness for out-of-band database updates.
                options.Caching.ClientStoreExpiration = TimeSpan.FromSeconds(cachingOptions.ClientStoreExpirationSeconds);
                options.Caching.ResourceStoreExpiration = TimeSpan.FromSeconds(cachingOptions.ResourceStoreExpirationSeconds);
                options.Caching.CorsExpiration = TimeSpan.FromSeconds(cachingOptions.CorsExpirationSeconds);
            })
            .AddAspNetIdentity<ApplicationUser>()
            .AddConfigurationStore(options =>
            {
                options.ConfigureDbContext = db => db.UseSqlServer(
                    configurationStoreConnectionString,
                    sql => sql
                        .MigrationsAssembly(typeof(Program).Assembly.FullName)
                        .EnableRetryOnFailure());
            })
            .AddConfigurationStoreCache()
            .AddOperationalStore(options =>
            {
                options.ConfigureDbContext = db => db.UseSqlServer(
                    operationalStoreConnectionString,
                    sql => sql
                        .MigrationsAssembly(typeof(Program).Assembly.FullName)
                        .EnableRetryOnFailure());

                // Off by default, which means expired authorisation codes, refresh tokens and
                // reference tokens accumulate in PersistedGrants forever. The symptom arrives
                // months later as slow token operations, and the cause is a one-line opt-in.
                options.EnableTokenCleanup = true;
                options.TokenCleanupInterval = 3600; // seconds; stated rather than inherited

                // RemoveConsumedTokens is deliberately left off: it discards refresh tokens once
                // used, which also discards the evidence reuse detection relies on. That is a
                // consumer's call, not a default worth propagating.
            });

        builder.Services.Replace(ServiceDescriptor.Transient<IClaimsService, AccountClaimsService>());

        isBuilder
            .AddBackChannelLogoutHttpClient(client =>
            {
                client.Timeout = backChannelLogoutPolicy.RequestTimeout;
            })
            .AddHttpMessageHandler(sp =>
                new BackChannelLogoutRequestValidationHandler(sp.GetRequiredService<BackChannelLogoutPolicy>()))
            .ConfigurePrimaryHttpMessageHandler(sp =>
                BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
                    sp.GetRequiredService<BackChannelLogoutPolicy>()));

        if (isDevelopmentOrTesting)
            isBuilder.AddDeveloperSigningCredential(false);
        else
        {
            X509Certificate2 cert = Pkcs12CertificateLoader.LoadFromConfiguration(
                builder.Configuration,
                "IdentityServer:SigningCertificatePath",
                "IdentityServer:SigningCertificatePassword",
                builder.Environment.ContentRootPath,
                "signing certificate");
            isBuilder.AddSigningCredential(cert);

            HostSecurityConfiguration.ValidateIssuerUri(configuredIssuerUri, requireHttps: true);
        }

        builder.Services.AddHealthChecks()
            .AddDbContextCheck<ConfigurationDbContext>("ConfigurationDb")
            .AddDbContextCheck<PersistedGrantDbContext>("OperationalDb");

        return builder;
    }
}
