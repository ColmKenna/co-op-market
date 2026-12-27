using CoopMarket.Services.AuditLogs;

namespace CoopMarket.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<PasswordResetResult> ResetPasswordAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.ResetPassword,
            userId.Value,
            userId.Value,
            () => ResetPasswordCoreAsync(userId, newPassword, cancellationToken),
            cancellationToken);

    private async Task<PasswordResetResult> ResetPasswordCoreAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
            return await _audit.AuditDeniedAsync(
                AuditAction.ResetPassword, AuditReasonCode.ValidationFailed, userId, userId,
                "Password is required.", PasswordResetResult.Failed("Password is required."), cancellationToken);

        PasswordResetOutcome outcome = await _store.ResetPasswordAsync(userId, newPassword, cancellationToken);
        switch (outcome.Status)
        {
            case PasswordResetStatus.UserNotFound:
                return await _audit.AuditDeniedAsync(AuditAction.ResetPassword, AuditReasonCode.NotFound, userId,
                    outcome.TargetName, "User not found.", PasswordResetResult.Failed("User not found."),
                    cancellationToken);

            case PasswordResetStatus.ValidationFailed:
                return await _audit.AuditDeniedAsync(AuditAction.ResetPassword, AuditReasonCode.ValidationFailed,
                    userId, outcome.TargetName, outcome.ErrorMessage!,
                    PasswordResetResult.Failed(outcome.ErrorMessage!), cancellationToken);
        }

        string? warningMessage = await CompleteMutationWithRevocationAsync(
            AuditAction.ResetPassword,
            userId,
            outcome.TargetName,
            "Password was reset by administrator",
            "Password was reset and access was revoked locally, but one or more clients could not be notified.",
            cancellationToken);

        return PasswordResetResult.Succeeded(warningMessage);
    }

    public Task<TwoFactorResetResult> ResetTwoFactorAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.ResetTwoFactor,
            context.Target.Value,
            context.Target.Value,
            () => ResetTwoFactorCoreAsync(context, cancellationToken),
            cancellationToken);

    private async Task<TwoFactorResetResult> ResetTwoFactorCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        TwoFactorResetOutcome outcome = await _store.ResetTwoFactorAsync(context, cancellationToken);
        switch (outcome.Status)
        {
            case TwoFactorResetStatus.UserNotFound:
                return await _audit.AuditDeniedAsync(AuditAction.ResetTwoFactor, AuditReasonCode.NotFound, userId,
                    outcome.TargetName, "User not found.", TwoFactorResetResult.Failed("User not found."), cancellationToken);

            case TwoFactorResetStatus.SelfActionBlocked:
                const string message = "Turn off your own two-factor sign-in on your account page.";
                return await _audit.AuditDeniedAsync(AuditAction.ResetTwoFactor, AuditReasonCode.SelfAction, userId,
                    outcome.TargetName, message, TwoFactorResetResult.Failed(message), cancellationToken);

            case TwoFactorResetStatus.ValidationFailed:
                return await _audit.AuditDeniedAsync(AuditAction.ResetTwoFactor, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName, outcome.ErrorMessage!, TwoFactorResetResult.Failed(outcome.ErrorMessage!), cancellationToken);
        }

        string? warningMessage = await CompleteMutationWithRevocationAsync(
            AuditAction.ResetTwoFactor,
            userId,
            outcome.TargetName,
            "Two-factor sign-in was turned off by administrator",
            "Two-factor sign-in was turned off and access was revoked locally, but one or more clients could not be notified.",
            cancellationToken);

        return TwoFactorResetResult.Succeeded(warningMessage);
    }

    public Task<UserSuspendResult> SuspendUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.SuspendUser,
            context.Target.Value,
            context.Target.Value,
            () => SuspendUserCoreAsync(context, cancellationToken),
            cancellationToken);

    private async Task<UserSuspendResult> SuspendUserCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        UserSuspendOutcome outcome = await _store.SuspendUserAsync(context, cancellationToken);
        switch (outcome.Status)
        {
            case UserSuspendStatus.UserNotFound:
                return await _audit.AuditDeniedAsync(AuditAction.SuspendUser, AuditReasonCode.NotFound, userId,
                    outcome.TargetName, "User not found.", UserSuspendResult.Failed("User not found."),
                    cancellationToken);

            case UserSuspendStatus.SelfActionBlocked:
                return await _audit.AuditDeniedAsync(AuditAction.SuspendUser, AuditReasonCode.SelfAction, userId,
                    outcome.TargetName, "Cannot suspend your own account.",
                    UserSuspendResult.Failed("You cannot suspend your own account."), cancellationToken);

            case UserSuspendStatus.ValidationFailed:
                return await _audit.AuditDeniedAsync(AuditAction.SuspendUser, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName, "Failed to suspend user.",
                    UserSuspendResult.Failed("Failed to suspend user."), cancellationToken);
        }

        string? warningMessage = await CompleteMutationWithRevocationAsync(
            AuditAction.SuspendUser,
            userId,
            outcome.TargetName,
            "User suspended manually by administrator",
            "User was suspended and access was revoked locally, but one or more clients could not be notified.",
            cancellationToken);

        return UserSuspendResult.Succeeded(warningMessage);
    }

    public Task<UserUnlockResult> UnlockUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        UserUnlockWorkflow.UnlockAsync(_store, _audit, context, cancellationToken);

    public Task<UserDeleteResult> DeleteUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.DeleteUser,
            context.Target.Value,
            context.Target.Value,
            () => DeleteUserCoreAsync(context, cancellationToken),
            cancellationToken);

    private async Task<UserDeleteResult> DeleteUserCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        UserDeleteOutcome outcome = await _store.DeleteUserAsync(context, cancellationToken);
        switch (outcome.Status)
        {
            case UserDeleteStatus.UserNotFound:
                return await _audit.AuditDeniedAsync(AuditAction.DeleteUser, AuditReasonCode.NotFound, userId,
                    outcome.TargetName, "User not found.", UserDeleteResult.Failed("User not found."),
                    cancellationToken);

            case UserDeleteStatus.SelfActionBlocked:
                return await _audit.AuditDeniedAsync(AuditAction.DeleteUser, AuditReasonCode.SelfAction, userId,
                    outcome.TargetName, "Cannot delete your own account.",
                    UserDeleteResult.Failed("You cannot delete your own account."), cancellationToken);

            case UserDeleteStatus.ValidationFailed:
                return await _audit.AuditDeniedAsync(AuditAction.DeleteUser, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName, "Failed to delete user.",
                    UserDeleteResult.Failed("Failed to delete user."), cancellationToken);
        }

        (bool grantsDeleted, List<string> clientIds) =
            await TryDeletePersistedGrantsOnDeleteAsync(userId, outcome.TargetName, cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.DeleteUser, userId, outcome.TargetName,
            "User deleted manually by administrator", cancellationToken);

        // External I/O is deliberately outside both database transactions. A failed client
        // notification cannot roll back the committed user deletion or grant deletion.
        string? warningMessage = grantsDeleted
            ? await SendBackChannelLogoutNotificationsAsync(
                userId,
                outcome.TargetName,
                clientIds,
                "User was deleted and access was revoked locally, but one or more clients could not be notified.",
                cancellationToken)
            : null;

        return UserDeleteResult.Succeeded(warningMessage);
    }

    private async Task<string?> CompleteMutationWithRevocationAsync(
        AuditAction action,
        UserId userId,
        string targetName,
        string successDetails,
        string logoutFailureWarning,
        CancellationToken cancellationToken)
    {
        await _audit.AuditSucceededAsync(action, userId, targetName, successDetails, cancellationToken);

        (_, List<string> clientIds) = await DeletePersistedGrantsAsync(userId, cancellationToken);

        // External I/O is deliberately outside both database transactions. A failed client
        // notification cannot roll back the committed mutation or grant deletion.
        return await SendBackChannelLogoutNotificationsAsync(
            userId, targetName, clientIds, logoutFailureWarning, cancellationToken);
    }

    private async Task<(bool GrantsDeleted, List<string> ClientIds)> TryDeletePersistedGrantsOnDeleteAsync(
        UserId userId,
        string targetName,
        CancellationToken cancellationToken)
    {
        // Delete grants for the user as well.
        try
        {
            (_, List<string> clientIds) = await DeletePersistedGrantsAsync(userId, cancellationToken);
            return (true, clientIds);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.RemoveGrantsOnUserDelete, userId, targetName, ex,
                cancellationToken);
            return (false, []);
        }
    }
}