using System.Text;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using CoopMarket.Data;
using CoopMarket.Security;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace CoopMarket.Pages.Account;

internal static class AccountPageExtensions
{
    /// <summary>
    ///     Continues to <paramref name="returnUrl" /> when it belongs to this site or to a sign-in request
    ///     from a registered client, and otherwise to the home page.
    /// </summary>
    public static IActionResult RedirectAfterSignIn(
        this PageModel page,
        IIdentityServerInteractionService interaction,
        string? returnUrl) =>
        new RedirectResult(
            returnUrl is not null && (interaction.IsValidReturnUrl(returnUrl) || page.Url.IsLocalUrl(returnUrl))
                ? returnUrl
                : "~/");

    /// <summary>The application whose sign-in request led to this page, if there is one.</summary>
    public static async Task<string?> GetClientIdAsync(
        this IIdentityServerInteractionService interaction, string? returnUrl, CancellationToken cancellationToken) =>
        (await interaction.GetAuthorizationContextAsync(returnUrl, cancellationToken))?.Client.ClientId;

    /// <summary>
    ///     Finds where to start a new sign-in at an application. A link in an email can't resume the original
    ///     request, because the application forgets it after 15 minutes and it belongs to one browser.
    /// </summary>
    /// <param name="page">The page that offers to sign in.</param>
    /// <param name="clients">The registered applications.</param>
    /// <param name="client">
    ///     The application's ID. Only a registered application is used, so changing it in a link can't send
    ///     anyone to another site.
    /// </param>
    /// <returns>The application's address and name, or this site's own sign-in page and no name.</returns>
    public static async Task<(string Url, string? ClientName)> FindSignInAddressAsync(
        this PageModel page, IClientStore clients, string? client) =>
        !string.IsNullOrEmpty(client) &&
        await clients.FindEnabledClientByIdAsync(client, page.HttpContext.RequestAborted) is
            { InitiateLoginUri: { Length: > 0 } uri } found
            ? (uri, found.ClientName)
            : (page.Url.Page("./Login")!, null);

    /// <summary>
    ///     Administrators are never remembered, because the same sign-in opens the admin console.
    /// </summary>
    public static async Task<bool> CanRememberAsync(this UserManager<ApplicationUser> userManager, ApplicationUser user) =>
        !await userManager.IsInRoleAsync(user, ProtectedAdminRoles.SysAdmin);

    /// <summary>Builds a full address for use in an email.</summary>
    public static string AbsolutePageUrl(this PageModel page, string pageName, object? values = null) =>
        page.Url.Page(pageName, pageHandler: null, values, page.Request.Scheme)
        ?? throw new InvalidOperationException($"No address could be built for the page '{pageName}'.");

    /// <param name="client">The ID of the application to go to after confirming.</param>
    public static async Task<string> CreateConfirmationLinkAsync(
        this PageModel page, UserManager<ApplicationUser> userManager, ApplicationUser user, string? client) =>
        page.AbsolutePageUrl("./ConfirmEmail", new
        {
            userId = user.Id,
            code = EncodeToken(await userManager.GenerateEmailConfirmationTokenAsync(user)),
            client
        });

    public static async Task<IReadOnlyList<AuthenticationScheme>> GetExternalProvidersAsync(
        this SignInManager<ApplicationUser> signInManager) =>
        (await signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

    /// <summary>
    ///     Keeps the current browser signed in after a change that rotates the user's security stamp. Every
    ///     other session is signed out.
    /// </summary>
    public static async Task RefreshCurrentSessionAsync(
        this SignInManager<ApplicationUser> signInManager,
        ISecurityStampCacheInvalidator stampCache,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        await stampCache.InvalidateUserAsync(user.Id, cancellationToken);
        await signInManager.RefreshSignInAsync(user);
    }

    /// <summary>Identity tokens contain characters that email programs and browsers can alter in a link.</summary>
    public static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    /// <returns>The token, or an empty string that Identity then rejects as invalid.</returns>
    public static string DecodeToken(string? encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded ?? string.Empty));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>Throws when an Identity change that has no user input to correct did not succeed.</summary>
    public static void EnsureSucceeded(this IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                "The account change failed: " + Describe(result.Errors));
    }

    /// <summary>Joins the messages, because a page shows only the first error for each input.</summary>
    public static string Describe(IEnumerable<IdentityError> errors) =>
        string.Join(" ", errors.Select(error => error.Description));
}
