using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Reads a geometry in the format WKT. Anything that does not belong in it is a <see cref="FormatException"/>.</summary>
internal ref partial struct WktReader
{
    private readonly List<MapGeometry> _geometries = [];
    private readonly ReadOnlySpan<char> _text;
    private Regex.ValueMatchEnumerator _tokens;

    /// <summary>The word, number or sign that is read next, or nothing at the end.</summary>
    private ReadOnlySpan<char> _next;

    private WktReader(string text)
    {
        _text = text;
        _tokens = Token().EnumerateMatches(text);
        Advance();
    }

    /// <summary>The geometry, or those in it when it is a collection, without the empty ones.</summary>
    public static IReadOnlyList<MapGeometry> Read(string text)
    {
        var reader = new WktReader(text.ToUpperInvariant());
        reader.ReadGeometry();
        return reader._next.IsEmpty ? reader._geometries : throw new FormatException();
    }

    private void ReadGeometry()
    {
        // The text comes from a user, who can put any number of collections in each other
        RuntimeHelpers.EnsureSufficientExecutionStack();

        string type = _next.ToString();
        Advance();
        _ = TryTake("Z") || TryTake("M") || TryTake("ZM");
        if (type == "GEOMETRYCOLLECTION")
        {
            if (!TryTake("EMPTY"))
            {
                ReadCollection();
            }

            return;
        }

        MapGeometryKind kind = MapGeometry.GetKind(type);
        if (!TryTake("EMPTY"))
        {
            List<IReadOnlyList<MapLocation>> parts = [];
            ReadParts(type, parts);
            _geometries.Add(new MapGeometry(kind, parts));
        }
    }

    private void ReadCollection()
    {
        Take("(");
        do
        {
            ReadGeometry();
        } while (TryTake(","));
        Take(")");
    }

    private void ReadParts(string type, List<IReadOnlyList<MapLocation>> parts)
    {
        string? typeInside = type switch
        {
            "MULTIPOLYGON" => "POLYGON",
            "POLYGON" or "MULTILINESTRING" => "LINESTRING",
            _ => null,
        };
        if (typeInside is null)
        {
            parts.Add(ReadPositions(canHaveParentheses: type == "MULTIPOINT"));
            return;
        }

        Take("(");
        do
        {
            ReadParts(typeInside, parts);
        } while (TryTake(","));
        Take(")");
    }

    private List<MapLocation> ReadPositions(bool canHaveParentheses)
    {
        List<MapLocation> positions = [];
        Take("(");
        do
        {
            bool hasParentheses = canHaveParentheses && TryTake("(");
            positions.Add(ReadPosition());
            if (hasParentheses)
            {
                Take(")");
            }
        } while (TryTake(","));
        Take(")");
        return positions;
    }

    private MapLocation ReadPosition()
    {
        if (!TryTakeNumber(out double longitude) || !TryTakeNumber(out double latitude))
        {
            throw new FormatException();
        }

        // The height and the measure, which the map does not show
        _ = TryTakeNumber(out _) && TryTakeNumber(out _);
        return new MapLocation(latitude, longitude);
    }

    private bool TryTakeNumber(out double number)
    {
        // .NET reads NaN and Infinity as numbers too
        bool isNumber =
            double.TryParse(_next, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number);
        if (isNumber)
        {
            Advance();
        }

        return isNumber;
    }

    private void Take(string token)
    {
        if (!TryTake(token))
        {
            throw new FormatException();
        }
    }

    private bool TryTake(string token)
    {
        bool isNext = _next.SequenceEqual(token);
        if (isNext)
        {
            Advance();
        }

        return isNext;
    }

    private void Advance() =>
        _next = _tokens.MoveNext() ? _text.Slice(_tokens.Current.Index, _tokens.Current.Length) : default;

    /// <summary>NetTopologySuite writes a dimension and EMPTY as one word, which are two here.</summary>
    [GeneratedRegex(@"(ZM?|M)(?=EMPTY)|[A-Z]+|[-+.0-9][-+.0-9E]*|\S")]
    private static partial Regex Token();
}
