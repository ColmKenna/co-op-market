using CoopMarket.Configuration;
using CoopMarket.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Accounts;

/// <summary>Saves a new account together with the names and consents given on the registration form.</summary>
public sealed class AccountRegistration(
    UserManager<ApplicationUser> userManager,
    ApplicationDbContext db,
    TimeProvider timeProvider)
{
    /// <summary>The claim that holds the name other members see.</summary>
    public const string DisplayNameClaim = "nickname";

    public async Task<IdentityResult> CreateAsync(
        ApplicationUser user,
        string displayName,
        string password,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Added before the user is created, because Identity then saves everything in one transaction.
        db.UserClaims.AddRange(
            new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "name", ClaimValue = user.FullName },
            new IdentityUserClaim<string> { UserId = user.Id, ClaimType = DisplayNameClaim, ClaimValue = displayName });
        db.ConsentRecords.AddRange(
            new ConsentRecord
            {
                UserId = user.Id,
                Kind = ConsentKind.PrivacyNotice,
                NoticeVersion = PrivacyNotice.Version,
                GivenAtUtc = now
            },
            new ConsentRecord { UserId = user.Id, Kind = ConsentKind.AgeOver18, GivenAtUtc = now });

        IdentityResult result;
        try
        {
            result = await userManager.CreateAsync(user, password);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();

            // Two requests for one address can both pass Identity's check. The username index stops the second.
            if (!await userManager.Users.AsNoTracking()
                    .AnyAsync(other => other.NormalizedUserName == user.NormalizedUserName, cancellationToken))
                throw;
            return IdentityResult.Failed(userManager.ErrorDescriber.DuplicateUserName(user.UserName!));
        }

        // A refused account must not leave its claims and consents waiting for the next save.
        if (!result.Succeeded)
            db.ChangeTracker.Clear();
        return result;
    }
}
