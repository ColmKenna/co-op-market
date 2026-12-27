using System.Security.Claims;
using CoopMarket.Api.Auth;

namespace CoopMarket.Api.UnitTests;

public sealed class EndpointActorExtensionsTests
{
    [Fact]
    public void Should_ReturnFalseAndNull_When_SubClaimIsMissing()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity());

        bool found = user.TryGetAccountId(out string? accountId);

        Assert.False(found);
        Assert.Null(accountId);
        Assert.Null(user.GetAccountId());
    }

    [Fact]
    public void Should_ReturnFalseAndNull_When_SubClaimIsEmpty()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "")]));

        bool found = user.TryGetAccountId(out string? accountId);

        Assert.False(found);
        Assert.Null(accountId);
        Assert.Null(user.GetAccountId());
    }

    [Fact]
    public void Should_ReturnTrueAndAccountId_When_SubClaimIsNonEmpty()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "acct-123")]));

        bool found = user.TryGetAccountId(out string? accountId);

        Assert.True(found);
        Assert.Equal("acct-123", accountId);
        Assert.Equal("acct-123", user.GetAccountId());
    }
}
