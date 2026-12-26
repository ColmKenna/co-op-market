using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

[Authorize]
internal sealed class LogoutModel(EndedSessions endedSessions, RoleSessionCookie roleSessionCookie) : PageModel
{
    /// <summary>Someone whose session had already ended comes back here after signing in again.</summary>
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        roleSessionCookie.Clear(Response);
        // Clearing the cookie doesn't stop a copy of it.
        await endedSessions.EndAsync(User, cancellationToken);

        return SignOut(
            new AuthenticationProperties { RedirectUri = "/Account/Login" },
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme);
    }
}
