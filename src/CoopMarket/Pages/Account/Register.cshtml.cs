using System.ComponentModel.DataAnnotations;
using CoopMarket.Accounts;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace CoopMarket.Pages.Account;

/// <summary>
///     Creates an account whose username is the email address. The page answers in the same way when the
///     address already has an account, and tells only the owner of the address, by email.
/// </summary>
[AllowAnonymous]
public sealed class RegisterModel(
    UserManager<ApplicationUser> userManager,
    AccountRegistration registration,
    IIdentityServerInteractionService interaction,
    IClientStore clients,
    AccountEmailSender emails,
    IOptions<AccountOptions> options) : PageModel
{
    [BindProperty] public InputModel Input { get; set; } = new();

    public string? ReturnUrl { get; private set; }

    /// <summary>
    ///     The application to go to after confirming. The form carries it, because the application's request
    ///     may have expired by the time the form is sent.
    /// </summary>
    [BindProperty] public string? Client { get; set; }

    /// <summary>The application's page to open then.</summary>
    [BindProperty] public string? ReturnPage { get; set; }

    /// <summary>For a visitor who decides not to register.</summary>
    public (string Url, string ClientName)? WayBack { get; private set; }

    public bool EmailSent { get; private set; }

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (!options.Value.AllowRegistration)
            context.Result = NotFound();
    }

    public async Task OnGetAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        (Client, ReturnPage) = await interaction.GetOriginAsync(returnUrl, HttpContext.RequestAborted);
        WayBack = await this.FindWayBackAsync(clients, Client, ReturnPage);
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        WayBack = await this.FindWayBackAsync(clients, Client, ReturnPage);
        if (!ModelState.IsValid)
            return Page();

        string email = Input.Email.Trim();
        var user = new ApplicationUser { UserName = email, Email = email, FullName = Input.FullName.Trim() };

        // Checked before looking for an existing account, so a weak password gets the same answer either way.
        List<IdentityError> passwordErrors = [];
        foreach (IPasswordValidator<ApplicationUser> validator in userManager.PasswordValidators)
            passwordErrors.AddRange((await validator.ValidateAsync(userManager, user, Input.Password)).Errors);

        if (passwordErrors.Count > 0)
        {
            ModelState.AddModelError("Input.Password", AccountPageExtensions.Describe(passwordErrors));
            return Page();
        }

        IdentityResult result = await registration.CreateAsync(
            user, Input.DisplayName.Trim(), Input.Password, HttpContext.RequestAborted);
        if (result.Succeeded)
        {
            await emails.SendConfirmationAsync(email, () => this.CreateConfirmationLinkAsync(userManager, user, Client, ReturnPage));
        }
        else if (result.Errors.All(IsDuplicate))
        {
            emails.SendAlreadyRegistered(
                email, this.AbsolutePageUrl("./Login"), this.AbsolutePageUrl("./ForgotPassword"));
        }
        else
        {
            ModelState.AddModelError("Input.Email",
                AccountPageExtensions.Describe(result.Errors.Where(error => !IsDuplicate(error))));
            return Page();
        }

        EmailSent = true;
        return Page();
    }

    private static bool IsDuplicate(IdentityError error) =>
        error.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName);

    public sealed class InputModel : NewPasswordInput
    {
        [Required(ErrorMessage = "Enter your full name.")]
        [StringLength(100)]
        public string FullName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Enter the name that others will see.")]
        [StringLength(50)]
        public string DisplayName { get; set; } = string.Empty;

        [Required]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        [StringLength(256)]
        public string Email { get; set; } = string.Empty;

        [Range(typeof(bool), "true", "true", ErrorMessage = "You must be 18 or older to create an account.")]
        public bool IsAdult { get; set; }

        [Range(typeof(bool), "true", "true", ErrorMessage = "Agree to the privacy notice to create an account.")]
        public bool AcceptsPrivacyNotice { get; set; }
    }
}
