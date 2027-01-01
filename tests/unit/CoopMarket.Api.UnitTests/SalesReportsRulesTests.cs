using CoopMarket.Api.Modules.Commerce;

namespace CoopMarket.Api.UnitTests;

public sealed class SalesReportsRulesTests
{
    [Theory]
    [InlineData(0, 0, "0")]
    [InlineData(0, 2, "0")]
    [InlineData(4, 1, "25")]
    [InlineData(3, 1, "33.3")]
    public void Should_ComputeConversionRate(int held, int orders, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            SalesReports.ComputeConversionRate(held, orders));

    [Theory]
    [InlineData("Alice", "Alice")]
    [InlineData("Alice, Bob", "\"Alice, Bob\"")]
    [InlineData("=SUM(A1:A2)", "'=SUM(A1:A2)")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@mention", "'@mention")]
    [InlineData("He said \"hi\"", "\"He said \"\"hi\"\"\"")]
    public void Should_EscapeAndNeutralizeCsvCells(string input, string expected) =>
        Assert.Equal(expected, SalesReports.CsvCell(input));
}
