using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Pages.Account;
using CoopMarket.Services;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace CoopMarket.Accounts;

/// <summary>
///     Validates and applies an email address change inside a transaction, revokes existing sessions,
///     and notifies the previous address.
/// </summary>
public sealed class EmailChangeConfirmation(
    UserManager<ApplicationUser> userManager,
    ApplicationDbContext db,
    IUserDetailsService userDetails,
    AccountEmailSender emails,
    IOptions<EmailOptions> emailOptions,
    TimeProvider timeProvider)
{
    public async Task<ConfirmationStep> GetInitialStepAsync(string? userId, string? email)
    {
        ApplicationUser? user = await userManager.FindUserByIdAsync(userId);
        string newEmail = email?.Trim() ?? string.Empty;
        return user is not null
               && newEmail.Length > 0
               && string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase)
            ? ConfirmationStep.AlreadyConfirmed
            : ConfirmationStep.Ask;
    }

    public async Task<ConfirmationStep> ConfirmAsync(
        string? userId,
        string? email,
        string? encodedToken,
        CancellationToken cancellationToken)
    {
        ApplicationUser? user = await userManager.FindUserByIdAsync(userId);
        string newEmail = email?.Trim() ?? string.Empty;
        if (user is null || newEmail.Length == 0)
            return ConfirmationStep.LinkRejected;

        if (string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase))
            return ConfirmationStep.AlreadyConfirmed;

        string? oldEmail = user.Email;
        string? oldUserName = user.UserName;
        bool updated = await db.ExecuteInTransactionAsync(
            (transaction, ct) => TryApplyEmailChangeAsync(
                user.Id, oldEmail, oldUserName, newEmail, encodedToken, transaction, ct),
            cancellationToken: cancellationToken);

        if (!updated)
            return ConfirmationStep.LinkRejected;

        // End every session and token issued under the previous address.
        await userDetails.RevokeAccessAndWaitForTokenBoundaryAsync(user.Id, timeProvider, cancellationToken);

        if (emailOptions.Value.IsConfigured && !string.IsNullOrWhiteSpace(oldEmail))
            emails.SendEmailChangedNotice(oldEmail);

        return ConfirmationStep.Confirmed;
    }

    private async Task<bool> TryApplyEmailChangeAsync(
        string userId,
        string? oldEmail,
        string? oldUserName,
        string newEmail,
        string? encodedToken,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        ApplicationUser? current = await userManager.FindByIdAsync(userId);
        if (current is null)
            return false;

        if (await HasEmailOrUserNameCollisionAsync(current.Id, newEmail, cancellationToken))
            return false;

        IdentityResult emailResult = await userManager.ChangeEmailAsync(
            current, newEmail, AccountPageExtensions.DecodeToken(encodedToken));
        if (!emailResult.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        if (oldEmail is not null && string.Equals(oldUserName, oldEmail, StringComparison.OrdinalIgnoreCase))
        {
            IdentityResult nameResult = await userManager.SetUserNameAsync(current, newEmail);
            if (!nameResult.Succeeded)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private Task<bool> HasEmailOrUserNameCollisionAsync(
        string currentUserId,
        string newEmail,
        CancellationToken cancellationToken)
    {
        string normalizedEmail = userManager.NormalizeEmail(newEmail) ?? newEmail.ToUpperInvariant();
        string normalizedName = userManager.NormalizeName(newEmail) ?? newEmail.ToUpperInvariant();
        return db.Users.AsNoTracking().AnyAsync(
            other => other.Id != currentUserId
                     && (other.NormalizedEmail == normalizedEmail || other.NormalizedUserName == normalizedName),
            cancellationToken);
    }
}
