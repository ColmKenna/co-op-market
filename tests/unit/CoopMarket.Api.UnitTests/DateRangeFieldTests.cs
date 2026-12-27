using CoopMarket.Web.Pages;
using CoopMarket.Web.Pages.Shared;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class DateRangeFieldTests
{
    [Theory]
    [InlineData("2026-07-01T23:30:00Z", "2026-07-02", "2027-07-02")]
    [InlineData("2026-12-31T23:30:00Z", "2026-12-31", "2027-12-31")]
    [InlineData("2028-02-29T12:00:00Z", "2028-02-29", "2029-02-28")]
    public void Should_ComputeIrishCalendarTodayToOneYearBounds(string utcNow, string expectedMin, string expectedMax)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse(utcNow, System.Globalization.CultureInfo.InvariantCulture));

        DateRangeField field = DateRangeField.WithinOneYear(
            id: "useBy",
            name: "useBy",
            label: "Use by",
            validationKey: "UseBy",
            value: "2026-08-01",
            clock: clock,
            contextHint: "The last day it will be good.");

        Assert.Equal(expectedMin, field.Min);
        Assert.Equal(expectedMax, field.Max);
        Assert.Equal("useBy-hint", field.HintId);
        Assert.Equal("useBy-error", field.ErrorId);
        Assert.Equal("useBy-hint useBy-error", field.DescribedBy);
        Assert.Equal($"The last day it will be good. {DateRangeField.WithinOneYearHint}", field.HintText);
    }

    [Fact]
    public void Should_UseRangeHintOnly_When_ContextHintIsOmitted()
    {
        DateRangeField field = DateRangeField.WithinOneYear(
            id: "day",
            name: "day",
            label: "Day",
            validationKey: "Day",
            value: null,
            today: new DateOnly(2026, 7, 2));

        Assert.Equal("2026-07-02", field.Min);
        Assert.Equal("2027-07-02", field.Max);
        Assert.Equal(DateRangeField.WithinOneYearHint, field.HintText);
        Assert.True(field.Required);
    }

    [Theory]
    [InlineData("2026-07-02", "2026-07-10", "2026-07-11", "2027-07-02", "Choose a date from 11 July 2026 to 2 July 2027.")]
    [InlineData("2026-07-10", "2026-07-10", "2026-07-11", "2027-07-10", "Choose a date from 11 July 2026 to 10 July 2027.")]
    [InlineData("2026-07-12", "2026-07-10", "2026-07-12", "2027-07-12", "Choose a date from 12 July 2026 to 12 July 2027.")]
    [InlineData("2026-07-12", null, "2026-07-12", "2027-07-12", "Choose a date from 12 July 2026 to 12 July 2027.")]
    public void Should_ComputeDynamicLaterDueDateBoundsAndHint(
        string todayText,
        string? currentDueOnText,
        string expectedMin,
        string expectedMax,
        string expectedRangeHint)
    {
        DateOnly today = DateOnly.Parse(todayText, System.Globalization.CultureInfo.InvariantCulture);
        DateOnly? currentDueOn = currentDueOnText is null
            ? null
            : DateOnly.Parse(currentDueOnText, System.Globalization.CultureInfo.InvariantCulture);

        DateRangeField field = DateRangeField.LaterDueDate(
            id: "dueOn",
            name: "dueOn",
            label: "New due date",
            validationKey: "DueOn",
            value: null,
            today: today,
            currentDueOn: currentDueOn);

        Assert.Equal(expectedMin, field.Min);
        Assert.Equal(expectedMax, field.Max);
        Assert.Equal(expectedRangeHint, field.RangeHint);
        Assert.Equal(expectedRangeHint, field.HintText);
    }
}
