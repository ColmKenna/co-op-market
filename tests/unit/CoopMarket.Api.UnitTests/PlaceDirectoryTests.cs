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

    [Theory]
    [InlineData("Cork", 1)]
    [InlineData("Cork", 25)]
    [InlineData("Cork", 100)]
    [InlineData("Cork", 500)]
    [InlineData("Dublin", 25)]
    [InlineData("Dublin", 500)]
    [InlineData("Carndonagh, Co. Donegal", 500)]
    public void Should_ContainEveryPlaceWithinExactHaversineRadius_When_ComputingBoundingBox(string centreName, int radiusKm)
    {
        Area centre = _places.Find(centreName)!;
        BoundingBox box = centre.BoundingBoxFor(radiusKm);

        foreach (string name in _places.Names)
        {
            Area candidate = _places.Find(name)!;
            double exactKm = ExactHaversineKm(centre, candidate);
            if (exactKm <= radiusKm)
            {
                Assert.InRange(candidate.Latitude, box.MinLatitude, box.MaxLatitude);
                Assert.InRange(candidate.Longitude, box.MinLongitude, box.MaxLongitude);
            }
        }
    }

    [Fact]
    public void Should_ClampBoundingBoxToValidGeographicLimits_When_NearPolesOrAntimeridian()
    {
        BoundingBox northPole = new Area("North", 89.5, -8.0).BoundingBoxFor(500);
        Assert.InRange(northPole.MinLatitude, -90, 90);
        Assert.Equal(90, northPole.MaxLatitude);
        Assert.Equal(-180, northPole.MinLongitude);
        Assert.Equal(180, northPole.MaxLongitude);

        BoundingBox southPole = new Area("South", -89.5, -8.0).BoundingBoxFor(500);
        Assert.Equal(-90, southPole.MinLatitude);
        Assert.InRange(southPole.MaxLatitude, -90, 90);
        Assert.Equal(-180, southPole.MinLongitude);
        Assert.Equal(180, southPole.MaxLongitude);

        BoundingBox eastAntimeridian = new Area("East", 52.0, 179.5).BoundingBoxFor(500);
        Assert.Equal(-180, eastAntimeridian.MinLongitude);
        Assert.Equal(180, eastAntimeridian.MaxLongitude);

        BoundingBox westAntimeridian = new Area("West", 52.0, -179.5).BoundingBoxFor(500);
        Assert.Equal(-180, westAntimeridian.MinLongitude);
        Assert.Equal(180, westAntimeridian.MaxLongitude);
    }

    private static double ExactHaversineKm(Area a, Area b)
    {
        const double earthDiameterKm = 2 * 6371;
        const double radian = Math.PI / 180;
        return earthDiameterKm * Math.Asin(Math.Sqrt(
            Math.Pow(Math.Sin((b.Latitude - a.Latitude) * radian / 2), 2) +
            (Math.Cos(a.Latitude * radian) * Math.Cos(b.Latitude * radian) *
             Math.Pow(Math.Sin((b.Longitude - a.Longitude) * radian / 2), 2))));
    }
}
