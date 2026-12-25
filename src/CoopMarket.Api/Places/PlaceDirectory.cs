using System.Globalization;

namespace CoopMarket.Api.Places;

/// <summary>The towns and villages people can choose from.</summary>
/// <remarks>To accept Eircodes or addresses later, look them up here and return an <see cref="Area" /> as well.</remarks>
internal sealed class PlaceDirectory
{
    private readonly Dictionary<string, Area> _areas = new(StringComparer.Create(
        CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace));

    public PlaceDirectory()
    {
        using Stream file = typeof(PlaceDirectory).Assembly.GetManifestResourceStream("CoopMarket.Api.Places.places.txt")!;
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#'))
                continue;

            string[] parts = line.Split('|');
            _areas.Add(parts[0], new Area(
                parts[0],
                double.Parse(parts[1], CultureInfo.InvariantCulture),
                double.Parse(parts[2], CultureInfo.InvariantCulture)));
        }

        Names = [.. _areas.Keys];
    }

    public IReadOnlyList<string> Names { get; }

    /// <summary>Finds a place by its full name. Capitals and accents don't matter.</summary>
    public Area? Find(string? name) => name is null ? null : _areas.GetValueOrDefault(name.Trim());
}

internal static class PlacesEndpoints
{
    public const string Unknown = "Choose a place from the list.";

    public static void MapPlacesEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/places", (PlaceDirectory places, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "public, max-age=86400";
            return places.Names;
        }).AllowAnonymous().WithTags("Places");
}
