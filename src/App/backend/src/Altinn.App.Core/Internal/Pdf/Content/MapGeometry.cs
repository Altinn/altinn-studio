using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

internal enum MapGeometryKind
{
    Points,
    Lines,
    Area,
}

/// <summary>Something drawn on a map. The parts of an area are its outlines, those of holes in it too.</summary>
internal sealed record MapGeometry(MapGeometryKind Kind, IReadOnlyList<IReadOnlyList<MapLocation>> Parts)
{
    /// <summary>
    /// Reads a text in the format GeoJSON or WKT, which both have the longitude first. Geometries without coordinates, which
    /// both allow, are left out.
    /// </summary>
    public static IReadOnlyList<MapGeometry> Parse(string text, bool isWkt)
    {
        try
        {
            if (isWkt)
            {
                return WktReader.Read(text);
            }

            using JsonDocument json = JsonDocument.Parse(text);
            return [.. ParseGeoJson(json.RootElement).Where(geometry => geometry.Parts.Count > 0)];
        }
        catch (Exception exception)
            when (exception is JsonException or FormatException or InsufficientExecutionStackException)
        {
            // The message is logged, and the one from .NET has a part of the text in it
            throw new FormatException(
                $"The map has a geometry that is not {(isWkt ? "WKT" : "GeoJSON")}, or of a type that the PDF cannot show."
            );
        }
    }

    private static IEnumerable<MapGeometry> ParseGeoJson(JsonElement json)
    {
        string type = json.GetProperty("type").GetString() ?? "";
        return type switch
        {
            "Feature" => json.GetProperty("geometry") is { ValueKind: not JsonValueKind.Null } geometry
                ? ParseGeoJson(geometry)
                : [],
            "FeatureCollection" => json.GetProperty("features").EnumerateArray().SelectMany(ParseGeoJson),
            "GeometryCollection" => json.GetProperty("geometries").EnumerateArray().SelectMany(ParseGeoJson),
            _ => [new MapGeometry(GetKind(type), [.. GetLines(json.GetProperty("coordinates"))])],
        };
    }

    /// <summary>The innermost lists of positions, however many lists they are in.</summary>
    private static IEnumerable<IReadOnlyList<MapLocation>> GetLines(JsonElement coordinates)
    {
        JsonElement first = coordinates.EnumerateArray().FirstOrDefault();
        if (first.ValueKind is JsonValueKind.Number)
        {
            return
            [
                [GetLocation(coordinates)],
            ];
        }

        bool isLine =
            first.ValueKind is JsonValueKind.Array
            && first.EnumerateArray().FirstOrDefault().ValueKind is JsonValueKind.Number;
        return isLine
            ?
            [
                [.. coordinates.EnumerateArray().Select(GetLocation)],
            ]
            : coordinates.EnumerateArray().SelectMany(GetLines);

        static MapLocation GetLocation(JsonElement position) =>
            new(Latitude: position[1].GetDouble(), Longitude: position[0].GetDouble());
    }

    public static MapGeometryKind GetKind(string type) =>
        type.ToUpperInvariant() switch
        {
            "POINT" or "MULTIPOINT" => MapGeometryKind.Points,
            "LINESTRING" or "MULTILINESTRING" => MapGeometryKind.Lines,
            "POLYGON" or "MULTIPOLYGON" => MapGeometryKind.Area,
            _ => throw new FormatException(),
        };
}

/// <summary>A place on the map, in degrees north and east.</summary>
internal readonly partial record struct MapLocation(double Latitude, double Longitude)
{
    /// <summary>Reads the latitude and longitude that a Map component stores, separated by a comma.</summary>
    public static MapLocation? Parse(string text) =>
        Pattern().Match(text) is { Success: true } match
            ? new MapLocation(Read(match.Groups["latitude"]), Read(match.Groups["longitude"]))
            : null;

    private static double Read(Capture number) => double.Parse(number.Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\s*(?<latitude>-?\d+(\.\d+)?)\s*,\s*(?<longitude>-?\d+(\.\d+)?)\s*$")]
    private static partial Regex Pattern();
}
