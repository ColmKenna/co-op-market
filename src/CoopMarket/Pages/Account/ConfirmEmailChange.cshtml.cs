using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Services;
using CoopMarket.Services.Users;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Pages.Account;

/// <summary>
///     Confirms an email address change when the user presses the button. Opening the link is not enough,
///     because mail scanners open links too.
/// </summary>
[AllowAnonymous]
public sealed class ConfirmEmailChangeModel(
    UserManager<ApplicationUser> userManager,
    ApplicationDbContext db,
    IUserDetailsService userDetails,
    IClientStore clients,
    AccountEmailSender emails,
    IOptions<EmailOptions> emailOptions,
    TimeProvider timeProvider) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Email { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }
    [BindProperty(SupportsGet = true)] public string? Client { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnPage { get; set; }

    public ConfirmationStep Step { get; private set; }
    public string SignInUrl { get; private set; } = string.Empty;
    public string? ClientName { get; private set; }

    public async Task OnGetAsync()
    {
        ApplicationUser? user = await FindUserAsync();
        string newEmail = Email?.Trim() ?? string.Empty;
        ConfirmationStep step = user is not null
                                && newEmail.Length > 0
                                && string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase)
            ? ConfirmationStep.AlreadyConfirmed
            : ConfirmationStep.Ask;
        await ShowAsync(step);
    }

    public async Task OnPostAsync(CancellationToken cancellationToken)
    {
        ApplicationUser? user = await FindUserAsync();
        string newEmail = Email?.Trim() ?? string.Empty;
        if (user is null || newEmail.Length == 0)
        {
            await ShowAsync(ConfirmationStep.LinkRejected);
            return;
        }

        if (string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase))
        {
            await ShowAsync(ConfirmationStep.AlreadyConfirmed);
            return;
        }

        string? oldEmail = user.Email;
        string? oldUserName = user.UserName;
        bool updated = await db.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            ApplicationUser? current = await userManager.FindByIdAsync(user.Id);
            if (current is null)
                return false;

            string normalizedEmail = userManager.NormalizeEmail(newEmail) ?? newEmail.ToUpperInvariant();
            string normalizedName = userManager.NormalizeName(newEmail) ?? newEmail.ToUpperInvariant();
            bool collision = await db.Users.AsNoTracking().AnyAsync(
                other => other.Id != current.Id
                         && (other.NormalizedEmail == normalizedEmail || other.NormalizedUserName == normalizedName),
                ct);
            if (collision)
                return false;

            IdentityResult emailResult = await userManager.ChangeEmailAsync(
                current, newEmail, AccountPageExtensions.DecodeToken(Code));
            if (!emailResult.Succeeded)
            {
                await transaction.RollbackAsync(ct);
                return false;
            }

            if (oldEmail is not null && string.Equals(oldUserName, oldEmail, StringComparison.OrdinalIgnoreCase))
            {
                IdentityResult nameResult = await userManager.SetUserNameAsync(current, newEmail);
                if (!nameResult.Succeeded)
                {
                    await transaction.RollbackAsync(ct);
                    return false;
                }
            }

            await transaction.CommitAsync(ct);
            return true;
        }, cancellationToken: cancellationToken);

        if (!updated)
        {
            await ShowAsync(ConfirmationStep.LinkRejected);
            return;
        }

        // End every session and token issued under the previous address.
        await userDetails.RevokeUserAccessAsync(
            new UserActionContext(CoopMarket.Services.Users.UserId.Create(user.Id), null), cancellationToken);

        // Tokens count time in whole seconds. Signing in within this one would look earlier than the change.
        await Task.Delay(TimeSpan.FromMilliseconds(1000 - timeProvider.GetUtcNow().Millisecond), timeProvider, cancellationToken);

        if (emailOptions.Value.IsConfigured && !string.IsNullOrWhiteSpace(oldEmail))
            emails.SendEmailChangedNotice(oldEmail);

        await ShowAsync(ConfirmationStep.Confirmed);
    }

    private async Task<ApplicationUser?> FindUserAsync() =>
        string.IsNullOrEmpty(UserId) ? null : await userManager.FindByIdAsync(UserId);

    private async Task ShowAsync(ConfirmationStep step)
    {
        Step = step;
        (SignInUrl, ClientName) = await this.FindSignInAddressAsync(clients, Client, ReturnPage);
    }
}
