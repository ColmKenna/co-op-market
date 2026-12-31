using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class ProjectFormValidatorTests
{
    private static readonly PlaceDirectory Places = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Should_ReturnCheckedForm_When_ProjectIsValid()
    {
        DateOnly today = Ireland.Today(_clock);
        var request = new ProjectRequest(
            "  Community garden clean-up  ",
            "  Bring gloves and a spade.  ",
            today.AddDays(14).ToString("yyyy-MM-dd"),
            "  cork  ",
            5);

        (CheckedProjectForm? details, Dictionary<string, string[]> errors) =
            ProjectFormValidator.Check(request, today, Places);

        Assert.Empty(errors);
        Assert.NotNull(details);
        Assert.Equal("Community garden clean-up", details.Title);
        Assert.Equal("Bring gloves and a spade.", details.Description);
        Assert.Equal(today.AddDays(14), details.ProjectDate);
        Assert.Equal("Cork", details.Area.Name);
        Assert.Equal(5, details.VolunteersNeeded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_RejectMissingTitle(string? title)
    {
        DateOnly today = Ireland.Today(_clock);
        (CheckedProjectForm? details, Dictionary<string, string[]> errors) = ProjectFormValidator.Check(
            new ProjectRequest(title, "Help needed.", today.AddDays(1).ToString("yyyy-MM-dd"), "Cork", 3),
            today, Places);

        Assert.Null(details);
        Assert.Contains("title", errors.Keys);
    }

    [Fact]
    public void Should_RejectOverlongTitleAndDescription()
    {
        DateOnly today = Ireland.Today(_clock);
        (CheckedProjectForm? details, Dictionary<string, string[]> errors) = ProjectFormValidator.Check(
            new ProjectRequest(
                new string('t', CommunityProject.TitleMaxLength + 1),
                new string('d', CommunityProject.DescriptionMaxLength + 1),
                today.AddDays(1).ToString("yyyy-MM-dd"),
                "Cork",
                3),
            today, Places);

        Assert.Null(details);
        Assert.Contains("title", errors.Keys);
        Assert.Contains("description", errors.Keys);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("not-a-date", false)]
    [InlineData("2026-06-14", false)]
    [InlineData("2026-06-15", true)]
    [InlineData("2027-06-15", true)]
    [InlineData("2027-06-16", false)]
    public void Should_ValidateProjectDateWithinOneYear(string? date, bool expectedValid)
    {
        DateOnly today = Ireland.Today(_clock);
        (CheckedProjectForm? details, Dictionary<string, string[]> errors) = ProjectFormValidator.Check(
            new ProjectRequest("Clean-up", "Help needed.", date, "Cork", 2),
            today, Places);

        if (expectedValid)
        {
            Assert.Empty(errors);
            Assert.NotNull(details);
        }
        else
        {
            Assert.Null(details);
            Assert.Equal([DateRangeParser.WithinOneYearError], errors["projectDate"]);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CommunityProject.MaxVolunteersNeeded + 1)]
    public void Should_RejectInvalidVolunteersNeeded(int? count)
    {
        DateOnly today = Ireland.Today(_clock);
        (CheckedProjectForm? details, Dictionary<string, string[]> errors) = ProjectFormValidator.Check(
            new ProjectRequest("Clean-up", "Help needed.", today.AddDays(1).ToString("yyyy-MM-dd"), "Cork", count),
            today, Places);

        Assert.Null(details);
        Assert.Contains("volunteersNeeded", errors.Keys);
    }

    [Fact]
    public void Should_RejectUnknownPlace()
    {
        DateOnly today = Ireland.Today(_clock);
        (CheckedProjectForm? details, Dictionary<string, string[]> errors) = ProjectFormValidator.Check(
            new ProjectRequest("Clean-up", "Help needed.", today.AddDays(1).ToString("yyyy-MM-dd"), "Atlantis", 2),
            today, Places);

        Assert.Null(details);
        Assert.Equal([PlacesEndpoints.Unknown], errors["place"]);
    }

    [Fact]
    public void Should_ValidateNearbyQuery()
    {
        (Area? validCentre, Dictionary<string, string[]> validErrors) =
            ProjectFormValidator.CheckNearby(new NearbyProjectsQuery("Cork", 25, true, 1), Places);
        Assert.NotNull(validCentre);
        Assert.Empty(validErrors);

        (Area? invalidCentre, Dictionary<string, string[]> invalidErrors) =
            ProjectFormValidator.CheckNearby(new NearbyProjectsQuery("Atlantis", 0, false, 0), Places);
        Assert.Null(invalidCentre);
        Assert.Contains("place", invalidErrors.Keys);
        Assert.Contains("radiusKm", invalidErrors.Keys);
        Assert.Contains("page", invalidErrors.Keys);
    }
}
