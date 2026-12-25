using System.ComponentModel.DataAnnotations;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using CoopMarket.Configuration;
using CoopMarket.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace CoopMarket.Pages.Account;

// Reachable before sign-in by definition; exempt from the fallback policy.
[AllowAnonymous]
public sealed class LoginModel(
    SignInManager<ApplicationUser> signInManager,
    IIdentityServerInteractionService interaction,
    IClientStore clients,
    IEventService events,
    IOptions<AccountOptions> accountOptions,
    IOptions<EmailOptions> emailOptions) : PageModel
{
    private readonly IEventService _events = events;
    private readonly IIdentityServerInteractionService _interaction = interaction;
    private readonly SignInManager<ApplicationUser> _signInManager = signInManager;

    [BindProperty] public InputModel Input { get; set; } = new();

    public string? ReturnUrl { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>Set by a page that sends the user here to sign in.</summary>
    [TempData] public string? SignInNotice { get; set; }

    /// <summary>The application that asked for this sign-in.</summary>
    public string? Client { get; private set; }

    /// <summary>The application's page that the visitor came from.</summary>
    public string? ReturnPage { get; private set; }

    /// <summary>For a visitor who decides not to sign in.</summary>
    public (string Url, string ClientName)? WayBack { get; private set; }

    /// <summary>The address to confirm, after the right password for an account that is waiting for it.</summary>
    public string? UnconfirmedEmail { get; private set; }
    public IReadOnlyList<AuthenticationScheme> ExternalProviders { get; private set; } = [];
    public bool AllowRegistration { get; } = accountOptions.Value.AllowRegistration;
    public bool AllowPasswordReset { get; } = emailOptions.Value.IsConfigured;

    public Task OnGetAsync(string? returnUrl) => LoadAsync(returnUrl);

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        await LoadAsync(returnUrl);

        if (!ModelState.IsValid) return Page();

        UserManager<ApplicationUser> users = _signInManager.UserManager;
        ApplicationUser? user = await users.FindByEmailAsync(Input.Username) ?? await users.FindByNameAsync(Input.Username);

        if (user is null)
            TakeAsLongAsAPasswordCheck();
        else if (await TrySignInUserAsync(users, user, returnUrl) is { } signInResult)
            return signInResult;

        await _events.RaiseAsync(new UserLoginFailureEvent(Input.Username, "invalid credentials"),
            HttpContext.RequestAborted);

        // The same words whatever went wrong, so they don't show whether an account exists.
        ErrorMessage = "Wrong email or password. After 5 wrong attempts, sign-in is paused for 15 minutes.";
        return Page();
    }

    private async Task<IActionResult?> TrySignInUserAsync(
        UserManager<ApplicationUser> users, ApplicationUser user, string? returnUrl)
    {
        bool rememberMe = Input.RememberMe && await users.CanRememberAsync(user);
        SignInResult result = await _signInManager.PasswordSignInAsync(
            user, Input.Password, rememberMe, true);

        if (result.Succeeded)
        {
            await _events.RaiseAsync(new UserLoginSuccessEvent(Input.Username, user.Id, Input.Username),
                HttpContext.RequestAborted);
            return this.RedirectAfterSignIn(_interaction, returnUrl);
        }

        if (result.RequiresTwoFactor)
            return RedirectToPage("./TwoFactor", new { returnUrl, rememberMe });

        // Identity refuses an unconfirmed account without looking at the password.
        if (result.IsNotAllowed && !await users.IsLockedOutAsync(user))
            return await HandleNotAllowedSignInAsync(users, user);

        if (result.IsLockedOut)
            TakeAsLongAsAPasswordCheck();

        return null;
    }

    private async Task<IActionResult?> HandleNotAllowedSignInAsync(
        UserManager<ApplicationUser> users, ApplicationUser user)
    {
        if (await users.CheckPasswordAsync(user, Input.Password))
        {
            await _events.RaiseAsync(new UserLoginFailureEvent(Input.Username, "email address not confirmed"),
                HttpContext.RequestAborted);
            UnconfirmedEmail = user.Email;
            return Page();
        }

        await users.AccessFailedAsync(user);
        return null;
    }

    private async Task LoadAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        ExternalProviders = await _signInManager.GetExternalProvidersAsync();
        (Client, ReturnPage) = await _interaction.GetOriginAsync(returnUrl, HttpContext.RequestAborted);
        WayBack = await this.FindWayBackAsync(clients, Client, ReturnPage);
    }

    /// <summary>Stops a quick refusal from showing that an address has no account, or that it is paused.</summary>
    private void TakeAsLongAsAPasswordCheck() =>
        _signInManager.UserManager.PasswordHasher.HashPassword(new ApplicationUser(), Input.Password);

    public sealed class InputModel
    {
        /// <summary>An email address, or the user name of an account that an administrator created.</summary>
        [Required(ErrorMessage = "Enter your email address.")]
        public string Username { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public bool RememberMe { get; set; }
    }
}
