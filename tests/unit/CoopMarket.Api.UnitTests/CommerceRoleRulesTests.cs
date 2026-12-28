using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class CommerceRoleRulesTests
{
    [Fact]
    public void Should_DefaultToSingleRole_When_DefaultRoleIsNull()
    {
        CommerceRole? resolved = CommerceProfiles.ResolveDefaultRole(
            [CommerceRole.Customer], null, out Dictionary<string, string[]>? errors);

        Assert.Equal(CommerceRole.Customer, resolved);
        Assert.Null(errors);
    }

    [Fact]
    public void Should_AcceptSingleRole_When_DefaultRoleMatches()
    {
        CommerceRole? resolved = CommerceProfiles.ResolveDefaultRole(
            [CommerceRole.Retailer], CommerceRole.Retailer, out Dictionary<string, string[]>? errors);

        Assert.Equal(CommerceRole.Retailer, resolved);
        Assert.Null(errors);
    }

    [Fact]
    public void Should_ReturnError_When_SingleRoleHasMismatchedDefault()
    {
        CommerceRole? resolved = CommerceProfiles.ResolveDefaultRole(
            [CommerceRole.Customer], CommerceRole.Retailer, out Dictionary<string, string[]>? errors);

        Assert.Null(resolved);
        Assert.NotNull(errors);
        Assert.Equal(["Choose one of your selected roles to start in."], errors["defaultRole"]);
    }

    [Fact]
    public void Should_ReturnChosenDefault_When_MultipleRolesIncludeDefault()
    {
        CommerceRole? resolved = CommerceProfiles.ResolveDefaultRole(
            [CommerceRole.Customer, CommerceRole.Retailer], CommerceRole.Retailer, out Dictionary<string, string[]>? errors);

        Assert.Equal(CommerceRole.Retailer, resolved);
        Assert.Null(errors);
    }

    [Fact]
    public void Should_ReturnError_When_MultipleRolesHaveNullDefault()
    {
        CommerceRole? resolved = CommerceProfiles.ResolveDefaultRole(
            [CommerceRole.Customer, CommerceRole.Retailer], null, out Dictionary<string, string[]>? errors);

        Assert.Null(resolved);
        Assert.NotNull(errors);
        Assert.Equal(["Choose which role to start in."], errors["defaultRole"]);
    }

    [Fact]
    public void Should_ReturnError_When_MultipleRolesHaveUnselectedDefault()
    {
        CommerceRole? resolved = CommerceProfiles.ResolveDefaultRole(
            [CommerceRole.Customer, CommerceRole.Retailer], CommerceRole.Wholesaler, out Dictionary<string, string[]>? errors);

        Assert.Null(resolved);
        Assert.NotNull(errors);
        Assert.Equal(["Choose which role to start in."], errors["defaultRole"]);
    }
}
