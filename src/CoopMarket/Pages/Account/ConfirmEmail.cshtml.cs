using CoopMarket.Data;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Pages.Account;

public enum ConfirmationStep
{
    Ask,
    Confirmed,
    AlreadyConfirmed,
    LinkRejected
}

/// <summary>
///     Confirms an address when the user presses the button. Opening the link is not enough, because mail
///     scanners open links too.
/// </summary>
[AllowAnonymous]
public sealed class ConfirmEmailModel(UserManager<ApplicationUser> userManager, IClientStore clients) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }

    /// <summary>The application to go to afterwards.</summary>
    [BindProperty(SupportsGet = true)] public string? Client { get; set; }

    /// <summary>The application's page to open then.</summary>
    [BindProperty(SupportsGet = true)] public string? ReturnPage { get; set; }

    public ConfirmationStep Step { get; private set; }

    public string SignInUrl { get; private set; } = string.Empty;

    public string? ClientName { get; private set; }

    public async Task OnGetAsync() =>
        await ShowAsync(await FindUserAsync() is { EmailConfirmed: true }
            ? ConfirmationStep.AlreadyConfirmed
            : ConfirmationStep.Ask);

    public async Task OnPostAsync()
    {
        ApplicationUser? user = await FindUserAsync();
        if (user is { EmailConfirmed: true })
            await ShowAsync(ConfirmationStep.AlreadyConfirmed);
        else if (user is not null &&
                 (await userManager.ConfirmEmailAsync(user, AccountPageExtensions.DecodeToken(Code))).Succeeded)
            await ShowAsync(ConfirmationStep.Confirmed);
        else
            await ShowAsync(ConfirmationStep.LinkRejected);
    }

    private async Task<ApplicationUser?> FindUserAsync() =>
        string.IsNullOrEmpty(UserId) ? null : await userManager.FindByIdAsync(UserId);

    private async Task ShowAsync(ConfirmationStep step)
    {
        Step = step;
        (SignInUrl, ClientName) = await this.FindSignInAddressAsync(clients, Client, ReturnPage);
    }
}
