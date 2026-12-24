using System.Security.Claims;
using CoopMarket.Web.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

[Authorize]
internal sealed class LogoutModel(EndedSessions endedSessions) : PageModel
{
    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // Clearing the cookie doesn't stop a copy of it.
        if (User.FindFirstValue("sid") is { } sessionId)
            await endedSessions.EndAsync(sessionId, cancellationToken);

        return SignOut(
            new AuthenticationProperties { RedirectUri = "/Account/Login" },
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme);
    }
}
