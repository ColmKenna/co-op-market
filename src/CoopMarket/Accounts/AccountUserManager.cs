using CoopMarket.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Accounts;

/// <summary>
///     Counts every wrong password and two-factor code, including those sent at the same time, and emails
///     the owner when sign-in is paused.
/// </summary>
public sealed class AccountUserManager(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> options,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger,
    ApplicationDbContext db,
    SignInPauseNotifier pauseNotifier,
    TimeProvider timeProvider)
    : UserManager<ApplicationUser>(
        store, options, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    public override Task<bool> IsLockedOutAsync(ApplicationUser user) =>
        Task.FromResult(user.LockoutEnabled && user.LockoutEnd > timeProvider.GetUtcNow());

    public override async Task<IdentityResult> AccessFailedAsync(ApplicationUser user)
    {
        while (!await IsLockedOutAsync(user))
        {
            bool isLastAttempt = user.AccessFailedCount + 1 >= Options.Lockout.MaxFailedAccessAttempts;
            user.AccessFailedCount = isLastAttempt ? 0 : user.AccessFailedCount + 1;
            if (isLastAttempt && user.LockoutEnabled)
                user.LockoutEnd = timeProvider.GetUtcNow() + Options.Lockout.DefaultLockoutTimeSpan;

            IdentityResult result = await UpdateAsync(user);
            if (result.Succeeded)
            {
                if (await IsLockedOutAsync(user))
                    await pauseNotifier.NotifyAsync(user);
                return result;
            }

            if (result.Errors.All(error => error.Code != nameof(IdentityErrorDescriber.ConcurrencyFailure)))
                return result;

            // Another request changed the account first. Identity would lose this attempt, so count it again.
            await db.Entry(user).ReloadAsync();
            if (db.Entry(user).State == EntityState.Detached)
                return result;
        }

        return IdentityResult.Success;
    }

    /// <summary>
    ///     Ends a pause caused by wrong attempts, which the caller must save. A suspension by an
    ///     administrator never ends by itself, so it lasts longer than any pause and stays.
    /// </summary>
    public void EndSignInPause(ApplicationUser user)
    {
        user.AccessFailedCount = 0;
        if (user.LockoutEnd <= timeProvider.GetUtcNow() + Options.Lockout.DefaultLockoutTimeSpan)
            user.LockoutEnd = null;
    }
}
