using System.Security.Claims;
using CoopMarket.Web.Services;

namespace CoopMarket.Api.UnitTests;

public sealed class ClaimsPrincipalExtensionsTests
{
    [Fact]
    public void Should_ReturnTrueAndDisplayName_When_NicknameClaimIsPresent()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("nickname", "Ally")], "Test"));

        Assert.True(user.TryGetDisplayName(out string displayName));
        Assert.Equal("Ally", displayName);
        Assert.True(user.HasDisplayName());
    }

    [Fact]
    public void Should_ReturnFalseAndEmptyString_When_NicknameClaimIsMissing()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "acct-1")], "Test"));

        Assert.False(user.TryGetDisplayName(out string displayName));
        Assert.Equal(string.Empty, displayName);
        Assert.False(user.HasDisplayName());
    }

    [Fact]
    public void Should_ReturnFalseAndEmptyString_When_NicknameClaimIsEmpty()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("nickname", "")], "Test"));

        Assert.False(user.TryGetDisplayName(out string displayName));
        Assert.Equal(string.Empty, displayName);
        Assert.False(user.HasDisplayName());
    }
}
