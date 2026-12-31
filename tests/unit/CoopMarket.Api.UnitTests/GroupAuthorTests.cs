using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.UnitTests;

public sealed class GroupAuthorTests
{
    [Theory]
    [InlineData("  Mary-Jane Smith ", "Mary-Jane")]
    [InlineData("Éadaoin O’Neill", "Éadaoin")]
    [InlineData("sam@example.org", "Member")]
    [InlineData("+3531234567", "Member")]
    public void Should_ShowOnlyTheFirstNameAndIrishJoinDate(string displayName, string expected)
    {
        var joined = new DateTimeOffset(2026, 6, 30, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(new GroupAuthor(expected, new DateOnly(2026, 7, 1)), GroupAuthor.From(displayName, joined));
    }
}
