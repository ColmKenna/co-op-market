using CoopMarket.Services.AuditLogs;

namespace CoopMarket.Services.Users;

internal static class UserUnlockWorkflow
{
    public static async Task<UserUnlockResult> UnlockAsync(
        IIdentityUserAdministrationStore store,
        CategoryAuditHelper audit,
        UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        try
        {
            (UserUnlockResult result, string targetName) = await store.UnlockUserAsync(context, cancellationToken);

            switch (result.Status)
            {
                case UserUnlockStatus.NotFound:
                    return await audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.NotFound, userId.Value, targetName,
                        "User not found.", result, cancellationToken);

                case UserUnlockStatus.SelfActionBlocked:
                    return await audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.SelfAction, userId.Value, targetName,
                        "Cannot unlock your own account.", result, cancellationToken);

                case UserUnlockStatus.Failed:
                    return await audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.ValidationFailed, userId.Value, targetName,
                        string.Join(" ", result.Errors), result, cancellationToken);
            }

            await audit.AuditSucceededAsync(
                AuditAction.Unlock, userId.Value, targetName,
                $"Unlocked user '{targetName}'", cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            await audit.AuditFailedAsync(AuditAction.Unlock, userId.Value, userId.Value, ex, cancellationToken);
            throw;
        }
    }
}