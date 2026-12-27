using CoopMarket.Api.Modules.Alerts.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

internal sealed record AlertEmailPreferenceValues(
    bool RequestsAndMessages,
    bool LoansAndReturns,
    bool ReviewsAndVouches,
    bool ReportsAndClaims,
    bool Business);

/// <summary>Loads and saves each member's optional email notification preferences.</summary>
internal sealed class AlertEmailPreferences(AlertsDbContext db, TimeProvider clock)
{
    public async Task<AlertEmailPreferenceValues> GetAsync(Guid memberId, CancellationToken cancellationToken)
    {
        AlertEmailPreferenceValues? saved = await db.EmailPreferences.AsNoTracking()
            .Where(preference => preference.MemberId == memberId)
            .Select(preference => new AlertEmailPreferenceValues(
                preference.RequestsAndMessages,
                preference.LoansAndReturns,
                preference.ReviewsAndVouches,
                preference.ReportsAndClaims,
                preference.Business))
            .SingleOrDefaultAsync(cancellationToken);

        return saved ?? new AlertEmailPreferenceValues(true, true, true, true, true);
    }

    public async Task<AlertEmailPreferenceValues> SaveAsync(
        Guid memberId, AlertEmailPreferenceValues values, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        while (true)
        {
            AlertEmailPreference? existing = await db.EmailPreferences
                .SingleOrDefaultAsync(preference => preference.MemberId == memberId, cancellationToken);
            if (existing is null)
            {
                db.EmailPreferences.Add(new AlertEmailPreference
                {
                    MemberId = memberId,
                    RequestsAndMessages = values.RequestsAndMessages,
                    LoansAndReturns = values.LoansAndReturns,
                    ReviewsAndVouches = values.ReviewsAndVouches,
                    ReportsAndClaims = values.ReportsAndClaims,
                    Business = values.Business,
                    UpdatedAtUtc = now
                });
            }
            else
            {
                existing.RequestsAndMessages = values.RequestsAndMessages;
                existing.LoansAndReturns = values.LoansAndReturns;
                existing.ReviewsAndVouches = values.ReviewsAndVouches;
                existing.ReportsAndClaims = values.ReportsAndClaims;
                existing.Business = values.Business;
                existing.UpdatedAtUtc = now;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return values;
            }
            catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
            {
                // Another request created the member's preference row first; reload and update it.
                db.ChangeTracker.Clear();
            }
        }
    }
}
