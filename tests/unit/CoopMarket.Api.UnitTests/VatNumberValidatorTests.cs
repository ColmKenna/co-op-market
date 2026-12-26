using CoopMarket.Api.Modules.Commerce;

namespace CoopMarket.Api.UnitTests;

public sealed class VatNumberValidatorTests
{
    [Theory]
    [InlineData("IE1234567T", "IE1234567T")]
    [InlineData("ie 1234567-t", "IE1234567T")]
    [InlineData("IE1234567WA", "IE1234567WA")]
    [InlineData("IE1234567WI", "IE1234567WI")]
    [InlineData("IE1234567TW", "IE1234567TW")]
    [InlineData("IE1A23456W", "IE1A23456W")]
    [InlineData("IE1+23456W", "IE1+23456W")]
    [InlineData("IE1*23456W", "IE1*23456W")]
    [InlineData("XI123456789", "XI123456789")]
    [InlineData("xi 123 4567 89", "XI123456789")]
    [InlineData("XI123456789012", "XI123456789012")]
    [InlineData("XIGD001", "XIGD001")]
    [InlineData("XIGD499", "XIGD499")]
    [InlineData("XIHA500", "XIHA500")]
    [InlineData("XIHA999", "XIHA999")]
    [InlineData("GB123456789", "GB123456789")]
    [InlineData("gb-123-4567-89", "GB123456789")]
    [InlineData("GB123456789012", "GB123456789012")]
    [InlineData("GBGD123", "GBGD123")]
    [InlineData("GBHA650", "GBHA650")]
    public void Should_AcceptAndNormalizeValidVatNumbers(string input, string expected)
    {
        bool ok = VatNumberValidator.TryNormalize(input, out string normalized);

        Assert.True(ok);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1234567T")] // missing prefix
    [InlineData("FR12345678901")] // unsupported country
    [InlineData("IE123456T")] // too short
    [InlineData("IE12345678T")] // too long
    [InlineData("IE1234567X")] // invalid check letter
    [InlineData("IE1234567TZ")] // invalid second letter
    [InlineData("XI12345678")] // 8 digits
    [InlineData("XI1234567890")] // 10 digits
    [InlineData("XIGD500")] // GD out of range
    [InlineData("XIHA499")] // HA out of range
    [InlineData("GB12345678A")] // non-digit
    public void Should_RejectInvalidVatNumbers(string? input)
    {
        bool ok = VatNumberValidator.TryNormalize(input, out string normalized);

        Assert.False(ok);
        Assert.Equal("", normalized);
    }
}
