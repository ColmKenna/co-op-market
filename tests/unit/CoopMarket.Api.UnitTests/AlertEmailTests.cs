using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class AlertEmailTests
{
    public static TheoryData<AlertKind> AllAlertKinds => new(Enum.GetValues<AlertKind>());

    [Fact]
    public void Should_KeepMandatoryAlertsOutsideOptionalGroups()
    {
        AlertKind[] mandatory =
        [
            AlertKind.DataDownloaded,
            AlertKind.AccountSuspended,
            AlertKind.AccountReinstated,
            AlertKind.MemberSuspended,
            AlertKind.WarningReceived,
            AlertKind.OwnListingTakenDown,
            AlertKind.VerificationApproved,
            AlertKind.VerificationRejected,
            AlertKind.VerificationExpired
        ];

        foreach (AlertKind kind in mandatory)
            Assert.Null(AlertEmailContent.GroupFor(kind));
    }

    [Theory]
    [MemberData(nameof(AllAlertKinds))]
    public void Should_ClassifyAndFormatEveryAlertKind_WithPreferencesLink(AlertKind kind)
    {
        AlertEmailGroup? group = AlertEmailContent.GroupFor(kind);
        Guid subjectId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        AlertEmailContentData formatted = AlertEmailContent.Format(
            kind, subjectId, "Ladder", "Ally", "https://coop-market.example/");

        Assert.NotEmpty(formatted.Subject);
        Assert.Contains("coop-market", formatted.Subject);
        Assert.Contains("https://coop-market.example/", formatted.Body);
        Assert.Contains("https://coop-market.example/account/notifications", formatted.Body);
        Assert.DoesNotContain("agora", formatted.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("agora", formatted.Body, StringComparison.OrdinalIgnoreCase);

        if (group is null)
            Assert.Contains("always sent", formatted.Body);
        else
            Assert.Contains("You can turn off this type of email", formatted.Body);
    }

    [Fact]
    public void Should_HandleMissingActorName_Gracefully()
    {
        AlertEmailContentData formatted = AlertEmailContent.Format(
            AlertKind.RequestReceived, Guid.NewGuid(), "Ladder", actorName: null, "https://coop-market.example");

        Assert.Contains("A former member", formatted.Body);
    }
}
