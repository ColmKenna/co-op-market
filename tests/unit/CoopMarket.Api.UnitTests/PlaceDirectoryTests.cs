using CoopMarket.Api.Places;

namespace CoopMarket.Api.UnitTests;

public sealed class PlaceDirectoryTests
{
    private readonly PlaceDirectory _places = new();

    [Theory]
    [InlineData("Mullingar, Co. Westmeath", "Mullingar, Co. Westmeath")]
    [InlineData("  dun laoghaire, dublin ", "Dún Laoghaire, Dublin")]
    [InlineData("Newcastle", null)] // there are three
    [InlineData("Newcastle, Co. Wicklow", "Newcastle, Co. Wicklow")]
    [InlineData("1 Main Street", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Should_FindOnlyFullNames(string? name, string? expected) => Assert.Equal(expected, _places.Find(name)?.Name);

    [Fact]
    public void Should_PlaceEverythingOnTheIslandToAboutAKilometre()
    {
        Assert.All(_places.Names, name =>
        {
            Area area = _places.Find(name)!;
            Assert.InRange(area.Latitude, 51.4, 55.5);
            Assert.InRange(area.Longitude, -10.7, -5.4);
            Assert.Equal(Math.Round(area.Latitude, 2), area.Latitude);
            Assert.Equal(Math.Round(area.Longitude, 2), area.Longitude);
            Assert.InRange(name.Length, 1, Area.NameMaxLength);
        });
        Assert.True(_places.Names.Count > 600);
    }
}
