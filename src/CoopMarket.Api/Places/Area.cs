namespace CoopMarket.Api.Places;

/// <summary>Roughly where something is. Nobody gives the site an exact address, so there is none to protect.</summary>
/// <param name="Name">What people see, such as "Mullingar, Co. Westmeath".</param>
/// <param name="Latitude">To about a kilometre.</param>
/// <param name="Longitude">To about a kilometre.</param>
internal sealed record Area(string Name, double Latitude, double Longitude)
{
    public const int NameMaxLength = 100;

    private const double EarthDiameterKm = 2 * 6371;
    private const double Radian = Math.PI / 180;

    /// <summary>To the whole kilometre, because both ends are only the middle of a town or village.</summary>
    public int DistanceKmTo(Area other) => (int)Math.Round(EarthDiameterKm * Math.Asin(Math.Sqrt(
        Math.Pow(Math.Sin((other.Latitude - Latitude) * Radian / 2), 2) +
        (Math.Cos(Latitude * Radian) * Math.Cos(other.Latitude * Radian) *
         Math.Pow(Math.Sin((other.Longitude - Longitude) * Radian / 2), 2)))));
}
