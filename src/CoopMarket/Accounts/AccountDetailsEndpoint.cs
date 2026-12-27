using CoopMarket.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Accounts;

/// <summary>What this server holds about a person, for the copy of their data that they can download.</summary>
internal sealed record AccountDetails(
    string? FullName, string? Email, string? PhoneNumber, bool UsesSecondFactor, IReadOnlyList<AccountConsent> Consents);

/// <param name="Kind">The name of a <see cref="ConsentKind" />.</param>
/// <param name="NoticeVersion">The privacy notice they agreed to, or null for a statement.</param>
/// <param name="GivenAtUtc">When they agreed or stated it.</param>
internal sealed record AccountConsent(string Kind, string? NoticeVersion, DateTimeOffset GivenAtUtc);

/// <summary>Lets the application that holds a member's data add their account details to the copy they asked for.</summary>
internal static class AccountDetailsEndpoint
{
    /// <summary>Allows reading and nothing else.</summary>
    public const string Scope = "accounts.read";

    public static IServiceCollection AddAccountDetails(this IServiceCollection services)
    {
        services.AddServerPolicy(Scope);
        return services;
    }

    public static void MapAccountDetails(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/accounts/{id}", async (
                string id, ApplicationDbContext db, HttpContext context, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var account = await db.Users.AsNoTracking()
                    .Where(user => user.Id == id)
                    .Select(user => new
                    {
                        user.FullName,
                        user.Email,
                        user.PhoneNumber,
                        user.TwoFactorEnabled,
                        Consents = db.ConsentRecords
                            .Where(consent => consent.UserId == user.Id)
                            .OrderBy(consent => consent.Id)
                            .Select(consent => new { consent.Kind, consent.NoticeVersion, consent.GivenAtUtc })
                            .ToList()
                    })
                    .SingleOrDefaultAsync(cancellationToken);
                if (account is null)
                    return Results.NotFound();

                return Results.Ok(new AccountDetails(
                    account.FullName, account.Email, account.PhoneNumber, account.TwoFactorEnabled,
                    [.. account.Consents.Select(consent => new AccountConsent(consent.Kind.ToString(), consent.NoticeVersion, consent.GivenAtUtc))]));
            })
            .RequireAuthorization(Scope);
}
