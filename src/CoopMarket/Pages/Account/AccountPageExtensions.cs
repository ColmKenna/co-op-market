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
    private const int MaxReturnPageLength = 500;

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

    /// <summary>
    ///     The application whose sign-in request led to this page, if there is one, and the page the visitor
    ///     came from there. An application names that page with the parameter "return_page".
    /// </summary>
    public static async Task<(string? Client, string? ReturnPage)> GetOriginAsync(
        this IIdentityServerInteractionService interaction, string? returnUrl, CancellationToken cancellationToken) =>
        await interaction.GetAuthorizationContextAsync(returnUrl, cancellationToken) is { } request
            ? (request.Client.ClientId, request.Parameters["return_page"])
            : (null, null);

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
    /// <param name="returnPage">The application's page to open after signing in.</param>
    /// <returns>The application's address and name, or this site's own sign-in page and no name.</returns>
    public static async Task<(string Url, string? ClientName)> FindSignInAddressAsync(
        this PageModel page, IClientStore clients, string? client, string? returnPage = null) =>
        await page.FindApplicationAsync(clients, client) is not { InitiateLoginUri: { } uri } found
            ? (page.Url.Page("./Login")!, null)
            : (page.IsPath(returnPage) ? QueryHelpers.AddQueryString(uri, "returnUrl", returnPage!) : uri, found.ClientName);

    /// <summary>Finds the way back for a visitor who decides not to sign in or register.</summary>
    /// <returns>The page at the application, or null when no application sent the visitor.</returns>
    public static async Task<(string Url, string ClientName)?> FindWayBackAsync(
        this PageModel page, IClientStore clients, string? client, string? returnPage) =>
        await page.FindApplicationAsync(clients, client) is { InitiateLoginUri: { } uri } found
            ? (new Uri(new Uri(uri), page.IsPath(returnPage) ? returnPage : "/").AbsoluteUri, found.ClientName ?? found.ClientId)
            : null;

    private static async Task<Client?> FindApplicationAsync(this PageModel page, IClientStore clients, string? client) =>
        !string.IsNullOrEmpty(client) &&
        await clients.FindEnabledClientByIdAsync(client, page.HttpContext.RequestAborted) is
            { InitiateLoginUri.Length: > 0 } found
            ? found
            : null;

    /// <summary>Whether this is a path, so that joining it to an application's address can't lead to another site.</summary>
    private static bool IsPath(this PageModel page, string? returnPage) =>
        returnPage is { Length: <= MaxReturnPageLength } && returnPage.StartsWith('/') && page.Url.IsLocalUrl(returnPage);

    /// <summary>Finds a user when an ID was supplied, or returns null when it was omitted.</summary>
    public static async Task<ApplicationUser?> FindUserByIdAsync(
        this UserManager<ApplicationUser> userManager, string? userId) =>
        string.IsNullOrEmpty(userId) ? null : await userManager.FindByIdAsync(userId);

    /// <summary>
    ///     Ends every session and token issued for the user, then waits until the next whole second so
    ///     new tokens issued immediately afterwards do not look earlier than the change.
    /// </summary>
    public static async Task RevokeAccessAndWaitForTokenBoundaryAsync(
        this IUserDetailsService userDetails,
        string userId,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        await userDetails.RevokeUserAccessAsync(
            new UserActionContext(UserId.Create(userId), null), cancellationToken);

        // Tokens count time in whole seconds. Signing in within this one would look earlier than the change.
        await Task.Delay(
            TimeSpan.FromMilliseconds(1000 - timeProvider.GetUtcNow().Millisecond),
            timeProvider,
            cancellationToken);
    }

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
    /// <param name="returnPage">The application's page to open.</param>
    public static async Task<string> CreateConfirmationLinkAsync(
        this PageModel page, UserManager<ApplicationUser> userManager, ApplicationUser user, string? client,
        string? returnPage) =>
        page.AbsolutePageUrl("./ConfirmEmail", new
        {
            userId = user.Id,
            code = EncodeToken(await userManager.GenerateEmailConfirmationTokenAsync(user)),
            client,
            returnPage = page.IsPath(returnPage) ? returnPage : null
        });

    /// <summary>Builds a confirmation link for changing a signed-in user's email address.</summary>
    public static async Task<string> CreateEmailChangeLinkAsync(
        this PageModel page, UserManager<ApplicationUser> userManager, ApplicationUser user, string newEmail,
        string? client, string? returnPage) =>
        page.AbsolutePageUrl("/Account/ConfirmEmailChange", new
        {
            userId = user.Id,
            email = newEmail,
            code = EncodeToken(await userManager.GenerateChangeEmailTokenAsync(user, newEmail)),
            client,
            returnPage = page.IsPath(returnPage) ? returnPage : null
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
