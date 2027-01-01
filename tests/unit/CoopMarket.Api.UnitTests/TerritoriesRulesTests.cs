using CoopMarket.Api.Modules.Commerce;

namespace CoopMarket.Api.UnitTests;

public sealed class TerritoriesRulesTests
{
    [Fact]
    public void Should_NormalizeAndDeduplicateValidCounties()
    {
        string[] result = Territories.NormalizeCounties(["cork", "Kerry", "Cork"], out string? error);

        Assert.Null(error);
        Assert.Equal(["Cork", "Kerry"], result);
    }

    [Fact]
    public void Should_RejectEmptyOrUnknownCounties()
    {
        Assert.Empty(Territories.NormalizeCounties([], out string? emptyError));
        Assert.NotNull(emptyError);

        Assert.Empty(Territories.NormalizeCounties(["Atlantis"], out string? invalidError));
        Assert.NotNull(invalidError);
    }
}
