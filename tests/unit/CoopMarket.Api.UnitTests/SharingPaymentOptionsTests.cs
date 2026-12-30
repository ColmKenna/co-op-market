using System.Globalization;
using CoopMarket.Api.Modules.Exchanges;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.UnitTests;

public sealed class SharingPaymentOptionsTests
{
    [Theory]
    [InlineData("0", 1250, 0)]
    [InlineData("5", 1250, 62)]
    [InlineData("2.5", 50, 1)]
    [InlineData("0.01", 9999, 0)]
    [InlineData("50", 99999999, 49999999)]
    public void Should_RoundTheCommissionDown(string percent, int cents, int commission) =>
        Assert.Equal(
            commission,
            new SharingPaymentOptions { CommissionPercent = decimal.Parse(percent, CultureInfo.InvariantCulture) }.CommissionOf(cents));

    [Theory]
    [InlineData(null, 0.0)]
    [InlineData("2.5", 2.5)]
    [InlineData("50", 50.0)]
    [InlineData("-1", null)]
    [InlineData("50.01", null)]
    [InlineData("2,5", null)]
    public void Should_AcceptOnlyASensibleRate(string? setting, double? percent)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection([new("SharingPayments:CommissionPercent", setting)]);
        builder.AddExchangesModule();
        using ServiceProvider services = builder.Services.BuildServiceProvider();
        IOptions<SharingPaymentOptions> options = services.GetRequiredService<IOptions<SharingPaymentOptions>>();

        if (percent is { } expected)
            Assert.Equal((decimal)expected, options.Value.CommissionPercent);
        else
            Assert.ThrowsAny<Exception>(() => options.Value);
    }
}
