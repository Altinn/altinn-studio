using System;
using System.Collections.Generic;
using System.Globalization;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// A 0-based character offset and 1-based line and column position in a YAML document.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly struct YamlMark : IEquatable<YamlMark>
{
    public YamlMark(int index, int line, int column)
    {
        Index = index;
        Line = line;
        Column = column;
    }

    public int Index { get; }
    public int Line { get; }
    public int Column { get; }

    public static bool operator ==(YamlMark left, YamlMark right) => left.Equals(right);

    public static bool operator !=(YamlMark left, YamlMark right) => !left.Equals(right);

    public bool Equals(YamlMark other) => Index == other.Index && Line == other.Line && Column == other.Column;

    public override bool Equals(object? obj) => obj is YamlMark other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = Index;
            hash = (hash * 397) ^ Line;
            hash = (hash * 397) ^ Column;
            return hash;
        }
    }

    public override string ToString() =>
        $"line {Line.ToString(CultureInfo.InvariantCulture)}, column {Column.ToString(CultureInfo.InvariantCulture)}";
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum YamlScalarStyle
{
    Plain,
    SingleQuoted,
    DoubleQuoted,
    Literal,
    Folded,
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlReadOptions
{
    public const int DefaultMaxDepth = 64;

    public static YamlReadOptions Default { get; } = new();

    public YamlReadOptions(int maxDepth = DefaultMaxDepth, bool allowDuplicateKeys = false)
    {
        if (maxDepth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be at least 1.");
        }

        MaxDepth = maxDepth;
        AllowDuplicateKeys = allowDuplicateKeys;
    }

    public int MaxDepth { get; }
    public bool AllowDuplicateKeys { get; }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract class YamlNode
{
    private protected YamlNode(YamlMark start, YamlMark end, string? anchor, string? tag)
    {
        Start = start;
        End = end;
        Anchor = anchor;
        Tag = tag;
    }

    public YamlMark Start { get; }
    public YamlMark End { get; }
    public string? Anchor { get; }
    public string? Tag { get; }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlScalar : YamlNode
{
    public YamlScalar(
        string value,
        YamlScalarStyle style,
        YamlMark start,
        YamlMark end,
        string? anchor = null,
        string? tag = null
    )
        : base(start, end, anchor, tag)
    {
        Value = value;
        Style = style;
    }

    public string Value { get; }
    public YamlScalarStyle Style { get; }
    public bool IsPlain => Style == YamlScalarStyle.Plain;
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlMappingEntry
{
    public YamlMappingEntry(YamlNode key, YamlNode value)
    {
        Key = key;
        Value = value;
    }

    public YamlNode Key { get; }
    public YamlNode Value { get; }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlMapping : YamlNode
{
    public YamlMapping(
        IReadOnlyList<YamlMappingEntry> entries,
        YamlMark start,
        YamlMark end,
        string? anchor = null,
        string? tag = null
    )
        : base(start, end, anchor, tag)
    {
        Entries = entries;
    }

    public IReadOnlyList<YamlMappingEntry> Entries { get; }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlSequence : YamlNode
{
    public YamlSequence(
        IReadOnlyList<YamlNode> items,
        YamlMark start,
        YamlMark end,
        string? anchor = null,
        string? tag = null
    )
        : base(start, end, anchor, tag)
    {
        Items = items;
    }

    public IReadOnlyList<YamlNode> Items { get; }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlAlias : YamlNode
{
    public YamlAlias(string name, YamlMark start, YamlMark end)
        : base(start, end, anchor: null, tag: null)
    {
        Name = name;
    }

    public string Name { get; }
}
