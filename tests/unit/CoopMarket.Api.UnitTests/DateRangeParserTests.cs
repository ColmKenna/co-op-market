using CoopMarket.Api.Validation;

namespace CoopMarket.Api.UnitTests;

public sealed class DateRangeParserTests
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    [Theory]
    [InlineData("2026-06-15", 2026, 6, 15)]
    [InlineData("2026-12-31", 2026, 12, 31)]
    [InlineData("2027-06-15", 2027, 6, 15)]
    public void Should_ParseDate_When_WithinOneYearInclusive(string input, int year, int month, int day)
    {
        bool parsed = DateRangeParser.TryParseWithinOneYear(input, Today, out DateOnly date);

        Assert.True(parsed);
        Assert.Equal(new DateOnly(year, month, day), date);
    }

    [Theory]
    [InlineData("2024-02-29", "2025-02-28", true)]
    [InlineData("2024-02-29", "2025-03-01", false)]
    [InlineData("2028-02-29", "2029-02-28", true)]
    [InlineData("2028-02-29", "2029-03-01", false)]
    public void Should_UseAddYearsUpperBound_When_TodayIsLeapDay(string todayText, string input, bool expected)
    {
        DateOnly today = DateOnly.Parse(todayText);

        bool parsed = DateRangeParser.TryParseWithinOneYear(input, today, out DateOnly date);

        Assert.Equal(expected, parsed);
        if (expected)
            Assert.Equal(DateOnly.Parse(input), date);
        else
            Assert.Equal(default, date);
    }

    [Theory]
    [InlineData("2026-06-14")]
    [InlineData("2027-06-16")]
    [InlineData("2020-01-01")]
    [InlineData("2030-01-01")]
    public void Should_RejectDate_When_OutsideOneYearRange(string input)
    {
        bool parsed = DateRangeParser.TryParseWithinOneYear(input, Today, out DateOnly date);

        Assert.False(parsed);
        Assert.Equal(default, date);
    }

    [Theory]
    [InlineData((string?)null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_RejectInput_When_NullOrBlank(string? input)
    {
        bool parsed = DateRangeParser.TryParseWithinOneYear(input, Today, out DateOnly date);

        Assert.False(parsed);
        Assert.Equal(default, date);
    }

    [Theory]
    [InlineData("15/06/2026")]
    [InlineData("2026-6-15")]
    [InlineData("2026-06-15T00:00:00")]
    [InlineData(" 2026-06-15 ")]
    [InlineData("2026-02-29")]
    [InlineData("2026-13-01")]
    [InlineData("not-a-date")]
    public void Should_RejectInput_When_FormatOrDateIsInvalid(string input)
    {
        bool parsed = DateRangeParser.TryParseWithinOneYear(input, Today, out DateOnly date);

        Assert.False(parsed);
        Assert.Equal(default, date);
    }

    [Fact]
    public void Should_ExposeStandardErrorMessage() =>
        Assert.Equal("Choose a date from today to a year from now.", DateRangeParser.WithinOneYearError);

    [Theory]
    [InlineData("2020-01-15", 2020, 1, 15)]
    [InlineData("2024-02-29", 2024, 2, 29)]
    [InlineData("2026-06-15", 2026, 6, 15)]
    [InlineData("2030-12-31", 2030, 12, 31)]
    public void Should_ParseIsoDate_When_ValidPastOrLeapDay(string input, int year, int month, int day)
    {
        bool parsed = DateRangeParser.TryParseIsoDate(input, out DateOnly date);

        Assert.True(parsed);
        Assert.Equal(new DateOnly(year, month, day), date);
    }

    [Theory]
    [InlineData((string?)null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_RejectIsoDate_When_NullOrBlank(string? input)
    {
        bool parsed = DateRangeParser.TryParseIsoDate(input, out DateOnly date);

        Assert.False(parsed);
        Assert.Equal(default, date);
    }

    [Theory]
    [InlineData("15/06/2026")]
    [InlineData("2026-6-15")]
    [InlineData("2026-06-15T00:00:00")]
    [InlineData(" 2026-06-15 ")]
    [InlineData("2026-02-29")]
    [InlineData("2026-13-01")]
    [InlineData("not-a-date")]
    public void Should_RejectIsoDate_When_FormatOrDateIsInvalid(string input)
    {
        bool parsed = DateRangeParser.TryParseIsoDate(input, out DateOnly date);

        Assert.False(parsed);
        Assert.Equal(default, date);
    }
}
