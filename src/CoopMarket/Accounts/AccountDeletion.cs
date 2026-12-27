using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Services;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Users;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace CoopMarket.Accounts;

public enum AccountDeletionResult
{
    /// <summary>The account is gone, now or since an earlier call.</summary>
    Deleted,

    /// <summary>The account runs or moderates the site. An administrator has to remove the role first.</summary>
    IsStaff
}

/// <summary>Deletes an account at the owner's request. Safe to repeat until it succeeds.</summary>
public sealed class AccountDeletion(
    ApplicationDbContext db,
    PersistedGrantDbContext grants,
    UserManager<ApplicationUser> users,
    IUserDetailsService userDetails,
    IAuditWriter audit,
    IOptions<EmailOptions> email,
    TimeProvider clock)
{
    public async Task<AccountDeletionResult> DeleteAsync(string accountId, CancellationToken cancellationToken)
    {
        if (await users.FindByIdAsync(accountId) is not { } account)
        {
            await DeletePersistedGrantsAsync(accountId, cancellationToken);
            return AccountDeletionResult.Deleted;
        }

        if (await IsStaffAsync(account))
            return AccountDeletionResult.IsStaff;

        // Ends every session and tells the applications. A cookie or token stops working without the account anyway.
        await userDetails.RevokeUserAccessAsync(
            new UserActionContext(UserId.Create(accountId), null), cancellationToken);

        AccountDeletionResult result = await db.ExecuteInTransactionAsync(
            (transaction, ct) => DeleteAccountInTransactionAsync(accountId, transaction, ct),
            cancellationToken: cancellationToken);
        if (result == AccountDeletionResult.IsStaff)
            return result;

        await audit.WriteAsync(new AdminAuditEvent(
            AuditCategory.User, AuditAction.DeleteUser, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            accountId, AuditLogEntry.DeletedAccount, Details: "Account deleted at its owner's request"), cancellationToken);

        // Someone may have signed in while the account was being deleted.
        await DeletePersistedGrantsAsync(accountId, cancellationToken);
        return AccountDeletionResult.Deleted;
    }

    private async Task<AccountDeletionResult> DeleteAccountInTransactionAsync(
        string accountId, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        // Read again, because access was revoked and someone may have given them a role.
        if (await users.FindByIdAsync(accountId) is not { } current)
            return AccountDeletionResult.Deleted;
        if (await IsStaffAsync(current))
            return AccountDeletionResult.IsStaff;

        await RemoveNamesFromHistoryAsync(current, cancellationToken);
        if (email.Value.IsConfigured && current.Email is { } address)
        {
            DateTime now = clock.GetUtcNow().UtcDateTime;
            db.DeletionNotices.Add(new DeletionNotice { Email = address, CreatedAtUtc = now, DueAtUtc = now });
        }

        // Claims, roles, tokens and consents go with it.
        EnsureIdentitySucceeded(await users.DeleteAsync(current));

        await transaction.CommitAsync(cancellationToken);
        return AccountDeletionResult.Deleted;
    }

    private Task DeletePersistedGrantsAsync(string accountId, CancellationToken cancellationToken) =>
        grants.PersistedGrants.Where(grant => grant.SubjectId == accountId).ExecuteDeleteAsync(cancellationToken);

    private static void EnsureIdentitySucceeded(IdentityResult result)
    {
        if (result.Succeeded)
            return;

        throw new InvalidOperationException(
            $"The account was not deleted: {string.Join(", ", result.Errors.Select(error => error.Code))}.");
    }

    private async Task<bool> IsStaffAsync(ApplicationUser account) =>
        await users.IsInRoleAsync(account, Config.SysAdminRole) || await users.IsInRoleAsync(account, Config.ModeratorRole);

    /// <summary>The entries stay, with the account's ID.</summary>
    private async Task RemoveNamesFromHistoryAsync(ApplicationUser account, CancellationToken cancellationToken)
    {
        const string gone = AuditLogEntry.DeletedAccount;
        await db.AuditLogEntries.Where(entry => entry.ActorSubjectId == account.Id)
            .ExecuteUpdateAsync(update => update
                .SetProperty(entry => entry.ActorName, entry => entry.ActorName == "" ? "" : gone)
                .SetProperty(entry => entry.IpAddress, (string?)null), cancellationToken);

        // A failed attempt to create an account has the name in place of an ID.
        // Split the target redaction into separate index-backed updates so SQL Server seeks
        // IX_AuditLogEntries_TargetId_Timestamp and IX_AuditLogEntries_TargetName instead of scanning.
        await RedactTargetsAsync(
            db.AuditLogEntries.Where(entry =>
                entry.TargetId == account.Id && entry.TargetName != null && entry.TargetName != account.Id),
            cancellationToken);

        string[] targetNames = new[] { account.UserName, account.Email }
            .Where(name => name is not null && !string.Equals(name, account.Id, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray()!;

        if (targetNames.Length == 1)
        {
            string targetName = targetNames[0];
            await RedactTargetsAsync(
                db.AuditLogEntries.Where(entry => entry.TargetName == targetName),
                cancellationToken);
        }
        else if (targetNames.Length == 2)
        {
            string first = targetNames[0];
            string second = targetNames[1];
            await RedactTargetsAsync(
                db.AuditLogEntries.Where(entry => entry.TargetName == first || entry.TargetName == second),
                cancellationToken);
        }
    }

    private static Task<int> RedactTargetsAsync(IQueryable<AuditLogEntry> entries, CancellationToken cancellationToken) =>
        entries.ExecuteUpdateAsync(update => update
            .SetProperty(entry => entry.TargetId, entry => entry.TargetId == entry.TargetName ? AuditLogEntry.DeletedAccount : entry.TargetId)
            .SetProperty(entry => entry.Details, entry => entry.Details!.Replace(entry.TargetName!, AuditLogEntry.DeletedAccount))
            .SetProperty(entry => entry.TargetName, AuditLogEntry.DeletedAccount), cancellationToken);
}
