using CoopMarket.Accounts;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Pages.Account;

/// <summary>
///     Confirms an email address change when the user presses the button. Opening the link is not enough,
///     because mail scanners open links too.
/// </summary>
[AllowAnonymous]
public sealed class ConfirmEmailChangeModel(
    EmailChangeConfirmation confirmation,
    IClientStore clients) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Email { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }
    [BindProperty(SupportsGet = true)] public string? Client { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnPage { get; set; }

    public ConfirmationStep Step { get; private set; }
    public string SignInUrl { get; private set; } = string.Empty;
    public string? ClientName { get; private set; }

    public async Task OnGetAsync() =>
        await ShowAsync(await confirmation.GetInitialStepAsync(UserId, Email));

    public async Task OnPostAsync(CancellationToken cancellationToken) =>
        await ShowAsync(await confirmation.ConfirmAsync(UserId, Email, Code, cancellationToken));

    private async Task ShowAsync(ConfirmationStep step)
    {
        Step = step;
        (SignInUrl, ClientName) = await this.FindSignInAddressAsync(clients, Client, ReturnPage);
    }
}
