using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>Opens the registration form on the sign-in server.</summary>
[AllowAnonymous]
public sealed class RegisterModel : PageModel
{
    public IActionResult OnGet(string? returnUrl) =>
        Challenge(
            new OpenIdConnectChallengeProperties { RedirectUri = Url.IsLocalUrl(returnUrl) ? returnUrl : "/", Prompt = "create" },
            OpenIdConnectDefaults.AuthenticationScheme);
}
