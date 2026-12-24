using System.Security.Claims;
using CoopMarket.Modules;
using CoopMarket.Web.Sessions.Data;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace CoopMarket.Web.Sessions;

/// <summary>Keeps the website's sessions in step with the sign-in server's.</summary>
internal static class WebsiteSessions
{
    /// <summary>The sign-in server adds this claim when the member ticked "Remember me".</summary>
    public const string RememberMeClaim = "remember_me";

    public static WebApplicationBuilder AddWebsiteSessions(this WebApplicationBuilder builder)
    {
        builder.AddModuleDatabase<SessionsDbContext>(SessionsDbContext.Schema, bundleName: "website");
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<EndedSessions>();
        builder.Services.AddHostedService<EndedSessionsCleanupService>();
        builder.Services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
            .Configure(ConfigureOpenIdConnectOptions);
        return builder;
    }

    public static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.ExpireTimeSpan = EndedSessions.SessionLifetime;
        options.SlidingExpiration = true;

        // The default renews only after half the time, so 30 idle days could end after 15.
        options.Events.OnCheckSlidingExpiration = context =>
        {
            context.ShouldRenew = context.ElapsedTime >= TimeSpan.FromDays(1);
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var endedSessions = context.HttpContext.RequestServices.GetRequiredService<EndedSessions>();
            if (await endedSessions.HasEndedAsync(context.Principal!, context.HttpContext.RequestAborted))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    }

    /// <summary>
    ///     Ends the session when the sign-in server refuses to renew its access, in case the notice sent to
    ///     <see cref="BackChannelLogoutEndpoint" /> was lost. Place it after authentication.
    /// </summary>
    public static IApplicationBuilder UseSessionRenewal(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.Identity?.IsAuthenticated == true && await IsRefusedAsync(context))
        {
            await context.RequestServices.GetRequiredService<EndedSessions>()
                .EndAsync(context.User, context.RequestAborted);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
        }

        await next(context);
    });

    private static void ConfigureOpenIdConnectOptions(OpenIdConnectOptions options)
    {
        // Lets the sign-in server lead back to this page from a confirmation email, which may be opened
        // on another device, and for someone who changes their mind.
        Func<RedirectContext, Task> redirect = options.Events.OnRedirectToIdentityProvider;
        options.Events.OnRedirectToIdentityProvider = context => HandleRedirectToIdentityProviderAsync(context, redirect);

        // Access token management may have added a step of its own.
        Func<TokenValidatedContext, Task> next = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = context => HandleTokenValidatedAsync(context, next);
    }

    private static Task HandleRedirectToIdentityProviderAsync(
        RedirectContext context,
        Func<RedirectContext, Task> redirect)
    {
        // Browsers fetch pictures and icons by themselves. A sign-in started for one would run beside
        // the visitor's own and replace its cookies, so their password form would be refused.
        if (context.Request.Headers["Sec-Fetch-Dest"].ToString() is not ("" or "document"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.HandleResponse();
            return Task.CompletedTask;
        }

        if (context.Properties.RedirectUri is { Length: > 1 } page)
            context.ProtocolMessage.SetParameter("return_page", page);
        return redirect(context);
    }

    private static async Task HandleTokenValidatedAsync(
        TokenValidatedContext context,
        Func<TokenValidatedContext, Task> next)
    {
        // The sign-in server may still have a session that ended here, for example when signing out
        // was interrupted. Ask for the password, or every sign-in would lead back to that session.
        var endedSessions = context.HttpContext.RequestServices.GetRequiredService<EndedSessions>();
        if (await endedSessions.HasEndedAsync(context.Principal!, context.HttpContext.RequestAborted))
        {
            context.HandleResponse();
            await context.HttpContext.ChallengeAsync(
                OpenIdConnectDefaults.AuthenticationScheme,
                new OpenIdConnectChallengeProperties
                {
                    RedirectUri = context.Properties!.RedirectUri, Prompt = "login"
                });
            return;
        }

        // Otherwise the cookie goes when the browser closes, as the sign-in server's does.
        context.Properties!.IsPersistent = context.Principal!.HasClaim(claim => claim.Type == RememberMeClaim);
        await next(context);
    }

    /// <summary>Renews the access if it is about to expire. A server that can't be reached hasn't refused.</summary>
    private static async Task<bool> IsRefusedAsync(HttpContext context)
    {
        TokenResult<UserToken> renewal = await context.RequestServices.GetRequiredService<IUserTokenManager>()
            .GetAccessTokenAsync(context.User, ct: context.RequestAborted);
        return !renewal.Succeeded && renewal.FailedResult.Error == "invalid_grant";
    }
}
