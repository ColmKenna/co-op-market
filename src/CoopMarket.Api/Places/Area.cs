namespace CoopMarket.Api.Places;

/// <summary>A conservative latitude/longitude range used to prefilter nearby searches before Haversine math.</summary>
internal readonly record struct BoundingBox(
    double MinLatitude, double MaxLatitude, double MinLongitude, double MaxLongitude);

/// <summary>Roughly where something is. Nobody gives the site an exact address, so there is none to protect.</summary>
/// <param name="Name">What people see, such as "Mullingar, Co. Westmeath".</param>
/// <param name="Latitude">To about a kilometre.</param>
/// <param name="Longitude">To about a kilometre.</param>
internal sealed record Area(string Name, double Latitude, double Longitude)
{
    public const int NameMaxLength = 100;

    private const double EarthRadiusKm = 6371;
    private const double EarthDiameterKm = 2 * EarthRadiusKm;
    private const double Radian = Math.PI / 180;
    private const double BoundingBoxMarginDegrees = 1e-6;

    /// <summary>To the whole kilometre, because both ends are only the middle of a town or village.</summary>
    public int DistanceKmTo(Area other) => (int)Math.Round(EarthDiameterKm * Math.Asin(Math.Sqrt(
        Math.Pow(Math.Sin((other.Latitude - Latitude) * Radian / 2), 2) +
        (Math.Cos(Latitude * Radian) * Math.Cos(other.Latitude * Radian) *
         Math.Pow(Math.Sin((other.Longitude - Longitude) * Radian / 2), 2)))));

    /// <summary>
    ///     Returns a conservative geographic bounding box around this area for <paramref name="radiusKm" />,
    ///     clamped to valid geographic limits so no in-radius location is excluded.
    /// </summary>
    public BoundingBox BoundingBoxFor(int radiusKm)
    {
        double latitudeDelta = (radiusKm / (EarthRadiusKm * Radian)) + BoundingBoxMarginDegrees;
        double minLatitude = Math.Max(-90, Latitude - latitudeDelta);
        double maxLatitude = Math.Min(90, Latitude + latitudeDelta);

        double maxAbsLatitude = Math.Max(Math.Abs(minLatitude), Math.Abs(maxLatitude));
        double cosMaxLatitude = Math.Cos(maxAbsLatitude * Radian);
        if (maxAbsLatitude >= 90 || cosMaxLatitude <= 0)
            return new BoundingBox(minLatitude, maxLatitude, -180, 180);

        double longitudeDelta = Math.Min(180, latitudeDelta / cosMaxLatitude);
        double minLongitude = Longitude - longitudeDelta;
        double maxLongitude = Longitude + longitudeDelta;
        if (minLongitude < -180 || maxLongitude > 180)
            return new BoundingBox(minLatitude, maxLatitude, -180, 180);

        return new BoundingBox(minLatitude, maxLatitude, minLongitude, maxLongitude);
    }
}
