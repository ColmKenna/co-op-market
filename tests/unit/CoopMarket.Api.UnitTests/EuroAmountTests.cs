using CoopMarket.Api.Validation;

namespace CoopMarket.Api.UnitTests;

public sealed class EuroAmountTests
{
    [Theory]
    [InlineData("12.50", 1250)]
    [InlineData(" 0.5 ", 50)]
    [InlineData("999999.99", 99999999)]
    [InlineData("0.49", null)]
    [InlineData("1000000", null)]
    [InlineData("12.505", null)]
    [InlineData("12,50", null)]
    [InlineData("-5", null)]
    [InlineData("€5", null)]
    public void Should_ReadAnAmountInEuro(string input, int? cents) =>
        Assert.Equal(cents, EuroAmount.ParseCents(input));
}
