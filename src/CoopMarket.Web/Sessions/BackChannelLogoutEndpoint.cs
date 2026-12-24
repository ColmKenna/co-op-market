using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CoopMarket.Web.Sessions;

/// <summary>
///     Receives the sign-in server's notice that a session has ended, as OpenID Connect Back-Channel Logout
///     1.0 defines it. Anyone can call this address, so only the server's signature makes a notice count.
/// </summary>
internal static class BackChannelLogoutEndpoint
{
    public const string Path = "/signout-backchannel";

    private const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";
    private const long MaxRequestBytes = 16 * 1024;

    public static async Task<IResult> HandleAsync(
        HttpContext context, IOptionsMonitor<OpenIdConnectOptions> options, EndedSessions endedSessions)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.HasFormContentType || context.Request.ContentLength is null or > MaxRequestBytes)
            return Results.BadRequest();

        IFormCollection form = await context.Request.ReadFormAsync(context.RequestAborted);
        JsonWebToken? notice = await ValidateAsync(
            form["logout_token"], options.Get(OpenIdConnectDefaults.AuthenticationScheme));
        if (notice is null)
            return Results.BadRequest();

        // The time in the notice, so that sending it again can't end a session that began since.
        // With a session ID, one browser signed out. Without it, the account's access was revoked.
        if (notice.TryGetPayloadValue("sid", out string sessionId))
            await endedSessions.EndAsync(sessionId, notice.IssuedAt, context.RequestAborted);
        else
            await endedSessions.EndAllAsync(notice.Subject, notice.IssuedAt, context.RequestAborted);

        return Results.Ok();
    }

    private static async Task<JsonWebToken?> ValidateAsync(string? token, OpenIdConnectOptions options)
    {
        var parameters = new TokenValidationParameters
        {
            ConfigurationManager = options.ConfigurationManager as BaseConfigurationManager,
            ValidAudience = options.ClientId,
            ValidTypes = ["logout+jwt"]
        };
        TokenValidationResult result = await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters);

        // An identity token is signed with the same key, and has a nonce but no logout event.
        return result is { IsValid: true, SecurityToken: JsonWebToken notice } &&
               notice.TryGetPayloadValue("events", out JsonElement events) &&
               events.ValueKind == JsonValueKind.Object &&
               events.TryGetProperty(LogoutEvent, out _) &&
               !notice.TryGetPayloadValue("nonce", out string _) &&
               notice.IssuedAt > DateTime.MinValue &&
               (notice.TryGetPayloadValue("sid", out string _) || !string.IsNullOrEmpty(notice.Subject))
            ? notice
            : null;
    }
}
