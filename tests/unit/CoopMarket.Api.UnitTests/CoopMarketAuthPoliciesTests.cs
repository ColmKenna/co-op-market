using System.Security.Claims;
using CoopMarket.Api.Auth;

namespace CoopMarket.Api.UnitTests;

public sealed class CoopMarketAuthPoliciesTests
{
    [Theory]
    [InlineData("api", true)]
    [InlineData("openid profile api offline_access", true)]
    [InlineData("openid profile", false)]
    [InlineData("api.read", false)]
    public void Should_MatchSpaceSeparatedTokens_When_HasRequiredScope(string scopeClaimValue, bool expected)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", scopeClaimValue)], "Test"));

        Assert.Equal(expected, CoopMarketAuthPolicies.HasRequiredScope(principal));
    }

    [Fact]
    public void Should_MatchAcrossMultipleScopeClaims_When_HasRequiredScope()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("scope", "openid"),
            new Claim("scope", "api")
        ], "Test"));

        Assert.True(CoopMarketAuthPolicies.HasRequiredScope(principal));
    }
}
