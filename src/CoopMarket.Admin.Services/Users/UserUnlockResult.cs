using Microsoft.AspNetCore.Identity;

namespace CoopMarket.Services.Users;

public enum UserUnlockStatus
{
    Succeeded,
    NotFound,
    SelfActionBlocked,
    Failed
}

public sealed record UserUnlockResult(UserUnlockStatus Status, IReadOnlyList<string> Errors)
{
    public static UserUnlockResult Succeeded { get; } = new(UserUnlockStatus.Succeeded, []);

    public static UserUnlockResult NotFound { get; } = new(UserUnlockStatus.NotFound, []);

    public static UserUnlockResult SelfActionBlocked { get; } = new(
        UserUnlockStatus.SelfActionBlocked,
        ["You cannot unlock your own account."]);

    public static UserUnlockResult Failed(IdentityResult result) => new(
        UserUnlockStatus.Failed,
        result.Errors
            .Select(error => error.Description)
            .Where(description => !string.IsNullOrWhiteSpace(description))
            .ToArray());
}