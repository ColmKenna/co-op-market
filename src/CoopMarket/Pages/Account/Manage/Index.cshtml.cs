using System.Net.Mail;
using System.Security.Claims;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Security;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace CoopMarket.Pages.Account.Manage;

/// <summary>A signed-in user's own account details and security settings. The fallback policy requires sign-in.</summary>
public sealed class IndexModel(
    SignInManager<ApplicationUser> signInManager,
    ISecurityStampCacheInvalidator stampCache,
    IClientStore clients,
    AccountEmailSender emails,
    IOptions<EmailOptions> emailOptions) : PageModel
{
    private const int MaxFullNameLength = 100;
    private const int MaxEmailLength = 256;
    private const int MaxPasswordLength = 128;

    private readonly UserManager<ApplicationUser> _userManager = signInManager.UserManager;

    [BindProperty(SupportsGet = true)] public string? Client { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnPage { get; set; }

    [BindProperty] public string? FullName { get; set; }
    [BindProperty] public string? NewEmail { get; set; }
    [BindProperty] public string? CurrentPassword { get; set; }
    [BindProperty] public string? NewPassword { get; set; }
    [BindProperty] public string? ConfirmNewPassword { get; set; }
    [BindProperty] public string? Code { get; set; }
    [TempData] public string? StatusMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }

    public string? UserName { get; private set; }
    public string? CurrentEmail { get; private set; }
    public bool HasPassword { get; private set; }
    public bool AllowEmailChange { get; } = emailOptions.Value.IsConfigured;
    public (string Url, string ClientName)? WayBack { get; private set; }
    public bool TwoFactorEnabled { get; private set; }
    public int RecoveryCodesLeft { get; private set; }
    public IReadOnlyList<string> RecoveryCodes { get; private set; } = [];
    public IList<UserLoginInfo> Logins { get; private set; } = [];
    public IReadOnlyList<AuthenticationScheme> OtherProviders { get; private set; } = [];

    /// <summary>False when it is the only way this user can sign in.</summary>
    public bool CanRemoveLogin { get; private set; }

    public Task<IActionResult> OnGetAsync() => WithUserAsync(ShowAsync);

    public Task<IActionResult> OnPostUpdateNameAsync() => WithUserAsync(async user =>
    {
        string trimmed = FullName?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxFullNameLength)
        {
            ModelState.AddModelError(nameof(FullName), $"Enter a full name of 1 to {MaxFullNameLength} characters.");
            return await ShowAsync(user);
        }

        user.FullName = trimmed;
        (await _userManager.UpdateAsync(user)).EnsureSucceeded();
        await SyncNameClaimAsync(user, trimmed);
        await signInManager.RefreshSignInAsync(user);

        StatusMessage = "Your name was updated.";
        return RedirectToPage(RouteValues());
    });

    public Task<IActionResult> OnPostChangeEmailAsync() => WithUserAsync(async user =>
    {
        if (!AllowEmailChange)
        {
            ErrorMessage = "Email changes are not available right now.";
            return RedirectToPage(RouteValues());
        }

        string trimmed = NewEmail?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxEmailLength || !IsValidEmail(trimmed))
        {
            ModelState.AddModelError(nameof(NewEmail), "Enter a valid email address.");
            return await ShowAsync(user);
        }

        if (string.Equals(trimmed, user.Email, StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(NewEmail), "Enter a different email address.");
            return await ShowAsync(user);
        }

        await SendEmailChangeOrWarningAsync(user, trimmed);

        // Answer identically whether or not another account already uses the address.
        StatusMessage = $"Check {trimmed} for a confirmation link. Your email address won't change until you confirm it.";
        return RedirectToPage(RouteValues());
    });

    public Task<IActionResult> OnPostChangePasswordAsync(CancellationToken cancellationToken) => WithUserAsync(async user =>
    {
        if (user.PasswordHash is null)
        {
            ErrorMessage = "You don't have a password set on this account.";
            return RedirectToPage(RouteValues());
        }

        ValidatePasswordChangeInput();
        if (!ModelState.IsValid)
            return await ShowAsync(user);

        if (!await ApplyPasswordChangeAsync(user, cancellationToken))
            return await ShowAsync(user);

        StatusMessage = "Your password was changed.";
        return RedirectToPage(RouteValues());
    });

    public Task<IActionResult> OnPostNewRecoveryCodesAsync() => WithUserAsync(async user =>
    {
        if (!await VerifyCodeAsync(user))
            return await ShowAsync(user);

        RecoveryCodes = [.. (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(
            user, EnableAuthenticatorModel.RecoveryCodeCount))!];
        return await ShowAsync(user);
    });

    public Task<IActionResult> OnPostDisableTwoFactorAsync(CancellationToken cancellationToken) => WithUserAsync(async user =>
    {
        if (!await VerifyCodeAsync(user))
            return await ShowAsync(user);

        (await _userManager.SetTwoFactorEnabledAsync(user, false)).EnsureSucceeded();
        (await _userManager.ResetAuthenticatorKeyAsync(user)).EnsureSucceeded();
        await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
        StatusMessage = "Two-factor sign-in is off.";
        return RedirectToPage(RouteValues());
    });

    public Task<IActionResult> OnPostLinkLoginAsync(string? provider) => WithUserAsync(async user =>
    {
        if (!(await signInManager.GetExternalProvidersAsync()).Any(scheme => scheme.Name == provider))
            return BadRequest();

        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        // The user id is checked on return, so a link cannot be completed in someone else's session.
        AuthenticationProperties properties = signInManager.ConfigureExternalAuthenticationProperties(
            provider, Url.Page("./Index", "LinkLoginCallback", RouteValues()), user.Id);
        return Challenge(properties, provider!);
    });

    public Task<IActionResult> OnGetLinkLoginCallbackAsync(CancellationToken cancellationToken) => WithUserAsync(async user =>
    {
        ExternalLoginInfo? login = await signInManager.GetExternalLoginInfoAsync(user.Id);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        if (login is null)
            ErrorMessage = "The other service did not sign you in, so nothing was linked.";
        else if (!(await _userManager.AddLoginAsync(user, login)).Succeeded)
            ErrorMessage = $"This {login.ProviderDisplayName} account is already linked to an account.";
        else
        {
            await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
            StatusMessage = $"You can now sign in with {login.ProviderDisplayName}.";
        }

        return RedirectToPage(RouteValues());
    });

    public Task<IActionResult> OnPostRemoveLoginAsync(string? provider, string? key, CancellationToken cancellationToken) =>
        WithUserAsync(async user =>
        {
            if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(key))
                return BadRequest();

            if (!CanRemove(user, await _userManager.GetLoginsAsync(user)))
            {
                ErrorMessage = "This is the only way you can sign in. Set a password first.";
                return RedirectToPage(RouteValues());
            }

            (await _userManager.RemoveLoginAsync(user, provider, key)).EnsureSucceeded();
            await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
            StatusMessage = "The sign-in was removed.";
            return RedirectToPage(RouteValues());
        });

    private async Task<IActionResult> WithUserAsync(Func<ApplicationUser, Task<IActionResult>> action) =>
        await _userManager.GetUserAsync(User) is { } user ? await action(user) : Challenge();

    private async Task<IActionResult> ShowAsync(ApplicationUser user)
    {
        UserName = user.UserName;
        CurrentEmail = user.Email;
        HasPassword = user.PasswordHash is not null;
        if (!ModelState.ContainsKey(nameof(FullName)))
            FullName = user.FullName;
        WayBack = await this.FindWayBackAsync(clients, Client, ReturnPage);
        TwoFactorEnabled = user.TwoFactorEnabled;
        RecoveryCodesLeft = TwoFactorEnabled ? await _userManager.CountRecoveryCodesAsync(user) : 0;
        Logins = await _userManager.GetLoginsAsync(user);
        CanRemoveLogin = CanRemove(user, Logins);
        OtherProviders = (await signInManager.GetExternalProvidersAsync())
            .Where(provider => Logins.All(login => login.LoginProvider != provider.Name))
            .ToList();
        return Page();
    }

    private object RouteValues() => new { client = Client, returnPage = ReturnPage };

    private async Task SyncNameClaimAsync(ApplicationUser user, string fullName)
    {
        Claim[] nameClaims = [.. (await _userManager.GetClaimsAsync(user)).Where(claim => claim.Type == "name")];
        var updatedClaim = new Claim("name", fullName);
        if (nameClaims.Length == 0)
        {
            (await _userManager.AddClaimAsync(user, updatedClaim)).EnsureSucceeded();
            return;
        }

        if (!string.Equals(nameClaims[0].Value, fullName, StringComparison.Ordinal))
            (await _userManager.ReplaceClaimAsync(user, nameClaims[0], updatedClaim)).EnsureSucceeded();
        if (nameClaims.Length > 1)
            (await _userManager.RemoveClaimsAsync(user, nameClaims[1..])).EnsureSucceeded();
    }

    private async Task SendEmailChangeOrWarningAsync(ApplicationUser user, string newEmail)
    {
        if (await IsEmailTakenByOtherAsync(user, newEmail))
        {
            emails.SendAlreadyRegistered(
                newEmail, this.AbsolutePageUrl("/Account/Login"), this.AbsolutePageUrl("/Account/ForgotPassword"));
            return;
        }

        await emails.SendEmailChangeConfirmationAsync(
            newEmail, () => this.CreateEmailChangeLinkAsync(_userManager, user, newEmail, Client, ReturnPage));
    }

    private async Task<bool> IsEmailTakenByOtherAsync(ApplicationUser user, string email)
    {
        ApplicationUser? existingByEmail = await _userManager.FindByEmailAsync(email);
        ApplicationUser? existingByName = await _userManager.FindByNameAsync(email);
        return (existingByEmail is not null && existingByEmail.Id != user.Id)
               || (existingByName is not null && existingByName.Id != user.Id);
    }

    private void ValidatePasswordChangeInput()
    {
        if (string.IsNullOrEmpty(CurrentPassword))
            ModelState.AddModelError(nameof(CurrentPassword), "Enter your current password.");

        if (string.IsNullOrEmpty(NewPassword))
            ModelState.AddModelError(nameof(NewPassword), "Enter a new password.");
        else if (NewPassword.Length > MaxPasswordLength)
            ModelState.AddModelError(nameof(NewPassword), $"Enter a password of up to {MaxPasswordLength} characters.");

        if (string.IsNullOrEmpty(ConfirmNewPassword))
            ModelState.AddModelError(nameof(ConfirmNewPassword), "Enter the new password again.");
        else if (!string.Equals(NewPassword, ConfirmNewPassword, StringComparison.Ordinal))
            ModelState.AddModelError(nameof(ConfirmNewPassword), "The passwords do not match.");
    }

    private async Task<bool> ApplyPasswordChangeAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        if (await _userManager.IsLockedOutAsync(user))
        {
            ModelState.AddModelError(nameof(CurrentPassword), "Too many attempts. Wait 15 minutes, then try again.");
            return false;
        }

        if (!await _userManager.CheckPasswordAsync(user, CurrentPassword!))
        {
            await _userManager.AccessFailedAsync(user);
            ModelState.AddModelError(nameof(CurrentPassword), "That password did not work, so nothing was changed.");
            return false;
        }

        IdentityResult result = await _userManager.ChangePasswordAsync(user, CurrentPassword!, NewPassword!);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(nameof(NewPassword), AccountPageExtensions.Describe(result.Errors));
            return false;
        }

        await _userManager.ResetAccessFailedCountAsync(user);
        await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
        if (emailOptions.Value.IsConfigured && !string.IsNullOrWhiteSpace(user.Email))
            emails.SendPasswordChangedNotice(user.Email, this.AbsolutePageUrl("/Account/ForgotPassword"));
        return true;
    }

    /// <summary>
    ///     Asks for a code again before weakening the account, so an unattended browser is not enough.
    ///     Wrong codes count towards lockout, as they do at sign-in.
    /// </summary>
    private async Task<bool> VerifyCodeAsync(ApplicationUser user)
    {
        if (!user.TwoFactorEnabled)
            return false;

        if (await _userManager.IsLockedOutAsync(user))
        {
            ModelState.AddModelError(nameof(Code), "Too many attempts. Wait 15 minutes, then try again.");
            return false;
        }

        string input = Code ?? string.Empty;
        bool isValid = TwoFactorCode.TryParseAuthenticatorCode(input, out string authenticatorCode)
            ? await _userManager.VerifyTwoFactorTokenAsync(
                user, TokenOptions.DefaultAuthenticatorProvider, authenticatorCode)
            : (await _userManager.RedeemTwoFactorRecoveryCodeAsync(
                user, TwoFactorCode.NormalizeRecoveryCode(input))).Succeeded;

        if (isValid)
        {
            await _userManager.ResetAccessFailedCountAsync(user);
            return true;
        }

        await _userManager.AccessFailedAsync(user);
        ModelState.AddModelError(nameof(Code), "That code did not work, so nothing was changed.");
        return false;
    }

    private static bool CanRemove(ApplicationUser user, IList<UserLoginInfo> logins) =>
        user.PasswordHash is not null || logins.Count > 1;

    private static bool IsValidEmail(string email) =>
        !email.Any(char.IsWhiteSpace)
        && MailAddress.TryCreate(email, out MailAddress? parsed)
        && string.Equals(parsed.Address, email, StringComparison.Ordinal)
        && parsed.Host.Contains('.');
}
