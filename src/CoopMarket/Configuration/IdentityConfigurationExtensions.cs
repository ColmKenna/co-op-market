using CoopMarket.Accounts;
using CoopMarket.Data;
using CoopMarket.Security;
using CoopMarket.Services.AuditLogs;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoopMarket.Configuration;

internal static class IdentityConfigurationExtensions
{
    internal static IServiceCollection AddCoopMarketIdentity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services
            .AddIdentity<ApplicationUser, IdentityRole>(options =>
            {
                // Accounts created by an administrator or by seeding are already confirmed.
                options.SignIn.RequireConfirmedEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Tokens.EmailConfirmationTokenProvider = EmailConfirmationTokenProvider.ProviderName;
                options.Tokens.ChangeEmailTokenProvider = EmailConfirmationTokenProvider.ProviderName;
                options.User.RequireUniqueEmail = true;

                // The sign-in page and the email to the owner state both numbers.
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddUserManager<AccountUserManager>()
            .AddSignInManager<AccountSignInManager>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<EmailConfirmationTokenProvider>(EmailConfirmationTokenProvider.ProviderName);

        services.AddScoped<AccountRegistration>();
        services.AddScoped<EmailChangeConfirmation>();
        services.AddScoped<SignInPauseNotifier>();

        // How long the links in password reset emails work. EmailConfirmationTokenOptions covers the others.
        services.Configure<DataProtectionTokenProviderOptions>(options =>
            options.TokenLifespan = TimeSpan.FromHours(1));

        services.AddExternalProviders(configuration);

        // Admin mutations rotate the Identity security stamp and evict the cached stamp
        // immediately after commit. Validate on every authenticated request via the
        // short-TTL in-memory cache backed by a single scalar lookup so steady-state
        // requests avoid IdentityDb reads while revoked cookies still fail immediately.
        services.AddMemoryCache();
        services.AddSingleton<MemorySecurityStampCache>();
        services.AddSingleton<ISecurityStampCache>(sp => sp.GetRequiredService<MemorySecurityStampCache>());
        services.AddSingleton<ISecurityStampCacheInvalidator>(sp => sp.GetRequiredService<MemorySecurityStampCache>());
        services.Configure<SecurityStampValidatorOptions>(options =>
            options.ValidationInterval = TimeSpan.Zero);
        services.Replace(ServiceDescriptor.Scoped<ISecurityStampValidator, ScalarSecurityStampValidator>());

        services.ConfigureApplicationCookie(options =>
        {
            options.LoginPath = "/Account/Login";
            options.LogoutPath = "/Account/Logout";
            options.AccessDeniedPath = "/Account/AccessDenied";

            // Stated rather than inherited. HttpOnly and Lax are already the framework defaults;
            // writing them down is the point, because a consumer reading this file should see the
            // decisions rather than have to know what ASP.NET Core picks when nobody chooses.
            options.Cookie.HttpOnly = true;

            // SameSite is deliberately not set here. IdentityServer's ASP.NET Identity integration
            // post-configures this cookie to SameSiteMode.None, after this callback runs, so that it
            // survives the cross-site contexts the protocol needs — front-channel logout iframes and
            // the check-session endpoint. Setting it here would be overwritten and would leave this
            // file claiming a value the application does not use.
            //
            // That makes Secure non-negotiable rather than merely advisable: browsers reject
            // SameSite=None unless the cookie is also Secure, and the previous default of
            // SameAsRequest would have emitted exactly that combination over plain HTTP.
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

            // The framework defaults, made visible. A template cannot know a consumer's risk
            // appetite; it can make sure they are looking at a knob rather than an absence.
            // Revocation does not wait for these — SecurityStampValidator above runs every request.
            options.ExpireTimeSpan = TimeSpan.FromDays(30);
            options.SlidingExpiration = true;

            // The default renews only after half the time, so 30 idle days could end after 15. "Remember me"
            // decides whether the browser keeps the cookie when it closes.
            options.Events.OnCheckSlidingExpiration = context =>
            {
                context.ShouldRenew = context.ElapsedTime >= TimeSpan.FromDays(1);
                return Task.CompletedTask;
            };

            // The person may be any member, so the permanent record leaves out what identifies them outside the site.
            // Pass the full path so telemetry logs capture it; EfAdminAuditStore clamps TargetName to MaxTargetNameLength for storage.
            Func<RedirectContext<CookieAuthenticationOptions>, Task> redirect = options.Events.OnRedirectToAccessDenied;
            options.Events.OnRedirectToAccessDenied = async context =>
            {
                await context.HttpContext.RequestServices.GetRequiredService<IAuditWriter>().WriteAsync(new AdminAuditEvent(
                    AuditCategory.Access,
                    AuditAction.OpenPage,
                    AuditOutcome.Denied,
                    AuditReasonCode.MissingPermission,
                    TargetName: context.Request.PathBase.Add(context.Request.Path).ToUriComponent(),
                    Details: $"Refused {context.Request.Method} request",
                    OmitsNameAndIpAddress: true));
                await redirect(context);
            };
        });

        // The short-lived cookies that carry a sign-in between its steps.
        foreach (string scheme in new[] { IdentityConstants.ExternalScheme, IdentityConstants.TwoFactorUserIdScheme })
            services.Configure<CookieAuthenticationOptions>(scheme, options =>
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always);

        return services;
    }
}
