using CoopMarket.Web.Pages;

namespace CoopMarket.Api.UnitTests;

public sealed class PageNumberClampTests
{
    [Theory]
    [InlineData(-5, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(1000, 1000)]
    [InlineData(1001, 1000)]
    public void Should_ClampPageNumberIntoValidRange_When_GivenBoundaryOrOutOfRangeValues(int input, int expected)
    {
        int clamped = PageNumberClamp.Clamp(input);

        Assert.Equal(expected, clamped);
    }
}
