using CoopMarket.Accounts;
using CoopMarket.Data;
using CoopMarket.Services.Users;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Pages.Account;

[AllowAnonymous]
public sealed class ResetPasswordModel(
    AccountUserManager userManager,
    IClientStore clients,
    IUserDetailsService userDetails,
    TimeProvider timeProvider) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }

    /// <summary>The application to go to afterwards.</summary>
    [BindProperty(SupportsGet = true)] public string? Client { get; set; }

    [BindProperty] public NewPasswordInput Input { get; set; } = new();

    public bool LinkRejected { get; private set; }

    /// <summary>Shown by the sign-in page.</summary>
    [TempData] public string? SignInNotice { get; set; }

    public async Task OnGetAsync() =>
        LinkRejected = await FindUserAsync() is not { } user ||
                       !await userManager.VerifyUserTokenAsync(
                           user,
                           userManager.Options.Tokens.PasswordResetTokenProvider,
                           UserManager<ApplicationUser>.ResetPasswordTokenPurpose,
                           AccountPageExtensions.DecodeToken(Code));

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return Page();

        ApplicationUser? user = await FindUserAsync();
        if (user is null)
        {
            LinkRejected = true;
            return Page();
        }

        // Only saved if the reset below succeeds. The link was sent to this address, so using it confirms it.
        user.EmailConfirmed = true;
        userManager.EndSignInPause(user);
        IdentityResult result = await userManager.ResetPasswordAsync(
            user, AccountPageExtensions.DecodeToken(Code), Input.Password);

        if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken)))
        {
            LinkRejected = true;
            return Page();
        }

        if (!result.Succeeded)
        {
            ModelState.AddModelError("Input.Password", AccountPageExtensions.Describe(result.Errors));
            return Page();
        }

        // Someone else may know the old password, so end every session and token issued with it.
        await userDetails.RevokeUserAccessAsync(new UserActionContext(CoopMarket.Services.Users.UserId.Create(user.Id), null), cancellationToken);

        // Tokens count time in whole seconds. Signing in within this one would look earlier than the reset,
        // and applications would refuse it.
        await Task.Delay(TimeSpan.FromMilliseconds(1000 - timeProvider.GetUtcNow().Millisecond), timeProvider, cancellationToken);

        SignInNotice = "Your password was changed, and you were signed out everywhere. Sign in with the new password.";
        return Redirect((await this.FindSignInAddressAsync(clients, Client)).Url);
    }

    private async Task<ApplicationUser?> FindUserAsync() =>
        string.IsNullOrEmpty(UserId) ? null : await userManager.FindByIdAsync(UserId);
}
