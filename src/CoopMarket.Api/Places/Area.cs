namespace CoopMarket.Api.Places;

/// <summary>Roughly where something is. Nobody gives the site an exact address, so there is none to protect.</summary>
/// <param name="Name">What people see, such as "Mullingar, Co. Westmeath".</param>
/// <param name="Latitude">To about a kilometre.</param>
/// <param name="Longitude">To about a kilometre.</param>
internal sealed record Area(string Name, double Latitude, double Longitude)
{
    public const int NameMaxLength = 100;
}
