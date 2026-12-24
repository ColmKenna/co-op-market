using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using Duende.IdentityServer.Services;
using Microsoft.Extensions.Options;

namespace CoopMarket.Accounts;

/// <summary>Tells an account's owner that wrong attempts have paused sign-in.</summary>
public sealed class SignInPauseNotifier(
    IHttpContextAccessor httpContextAccessor,
    LinkGenerator links,
    AccountEmailSender emails,
    IOptions<EmailOptions> options)
{
    public async Task NotifyAsync(ApplicationUser user)
    {
        if (!options.Value.IsConfigured || user.Email is null || httpContextAccessor.HttpContext is not { } context)
            return;

        // Resolved here because IdentityServer's services depend on the user manager, which uses this class.
        var interaction = context.RequestServices.GetRequiredService<IIdentityServerInteractionService>();
        string? client = (await interaction.GetAuthorizationContextAsync(
            context.Request.Query["returnUrl"], context.RequestAborted))?.Client.ClientId;

        string link = links.GetUriByPage(context, "/Account/ForgotPassword", handler: null, new { client })
                      ?? throw new InvalidOperationException("No address could be built for the password reset page.");
        emails.SendSignInPaused(user.Email, link);
    }
}
