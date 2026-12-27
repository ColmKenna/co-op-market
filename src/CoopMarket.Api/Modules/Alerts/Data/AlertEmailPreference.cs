namespace CoopMarket.Api.Modules.Alerts.Data;

/// <summary>The optional alert email groups a member can turn off. Security and suspension emails are always sent.</summary>
public enum AlertEmailGroup
{
    RequestsAndMessages = 1,
    LoansAndReturns = 2,
    ReviewsAndVouches = 3,
    ReportsAndClaims = 4,
    Business = 5
}

/// <summary>A member's email notification preferences. Every group starts turned on.</summary>
internal sealed class AlertEmailPreference
{
    public required Guid MemberId { get; init; }
    public bool RequestsAndMessages { get; set; } = true;
    public bool LoansAndReturns { get; set; } = true;
    public bool ReviewsAndVouches { get; set; } = true;
    public bool ReportsAndClaims { get; set; } = true;
    public bool Business { get; set; } = true;
    public required DateTimeOffset UpdatedAtUtc { get; set; }

    public bool IsEnabled(AlertEmailGroup group) => group switch
    {
        AlertEmailGroup.RequestsAndMessages => RequestsAndMessages,
        AlertEmailGroup.LoansAndReturns => LoansAndReturns,
        AlertEmailGroup.ReviewsAndVouches => ReviewsAndVouches,
        AlertEmailGroup.ReportsAndClaims => ReportsAndClaims,
        AlertEmailGroup.Business => Business,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown alert email group.")
    };
}
