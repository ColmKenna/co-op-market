using System.ComponentModel.DataAnnotations;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace CoopMarket.Pages.Account;

/// <summary>
///     Sends a new confirmation link and stops the earlier ones working. The answer is the same whether or
///     not the address has an account.
/// </summary>
[AllowAnonymous]
public sealed class ResendConfirmationModel(
    UserManager<ApplicationUser> userManager,
    AccountEmailSender emails,
    IOptions<EmailOptions> options) : PageModel
{
    [BindProperty]
    [Required]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    /// <summary>The application to go to after confirming.</summary>
    [BindProperty(SupportsGet = true)] public string? Client { get; set; }

    /// <summary>The application's page to open then.</summary>
    [BindProperty(SupportsGet = true)] public string? ReturnPage { get; set; }

    public bool EmailSent { get; private set; }

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        // Works while registration is off, because people may still be waiting to confirm.
        if (!options.Value.IsConfigured)
            context.Result = NotFound();
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        ApplicationUser? user = await userManager.FindByEmailAsync(Email.Trim());
        if (user?.Email is { } address)
        {
            if (user.EmailConfirmed)
                emails.SendAlreadyRegistered(
                    address, this.AbsolutePageUrl("./Login"), this.AbsolutePageUrl("./ForgotPassword"));
            else
                await emails.SendConfirmationAsync(address, async () =>
                {
                    // Every earlier link contains the old stamp.
                    (await userManager.UpdateSecurityStampAsync(user)).EnsureSucceeded();
                    return await this.CreateConfirmationLinkAsync(userManager, user, Client, ReturnPage);
                });
        }

        EmailSent = true;
        return Page();
    }
}
