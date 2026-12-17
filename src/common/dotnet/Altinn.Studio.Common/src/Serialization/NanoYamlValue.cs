using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Serialization;

/// <summary>The kinds of value in a YAML document, with scalars typed by the core schema.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum NanoYamlType
{
    /// <summary>No value: a property that is not there, or a default <see cref="NanoYamlValue"/>.</summary>
    Undefined,

    /// <summary>An empty value, <c>~</c> or <c>null</c>.</summary>
    Null,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Boolean,

    /// <summary>A whole number, in decimal, hexadecimal or octal.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches YAML terminology.")]
    Integer,

    /// <summary>A number with a fraction or an exponent, an infinity or not a number.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches YAML terminology.")]
    Float,

    /// <summary>Any other scalar, and every quoted or block scalar.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches YAML terminology.")]
    String,

    /// <summary>A mapping of keys to values.</summary>
    Mapping,

    /// <summary>A sequence of values.</summary>
    Sequence,

    /// <summary>A reference to an anchor, such as <c>*name</c>. The reader does not follow it.</summary>
    Alias,
}

/// <summary>How a scalar is written in the document.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum NanoYamlScalarStyle
{
    /// <summary>Without quotes.</summary>
    Plain,

    /// <summary>In single quotes.</summary>
    SingleQuoted,

    /// <summary>In double quotes, where escapes are read.</summary>
    DoubleQuoted,

    /// <summary>A block scalar after <c>|</c>, which keeps its line breaks.</summary>
    Literal,

    /// <summary>A block scalar after <c>&gt;</c>, which folds its line breaks to spaces.</summary>
    Folded,
}

/// <summary>
/// A value in a document that a <see cref="NanoYamlReader"/> has read, with the same members as
/// <see cref="NanoJsonValue"/> where YAML has the same thing. The reader has checked the whole document, so nothing
/// here fails because of what the document says.
/// </summary>
/// <remarks>
/// A scalar that is not a string is always written plainly, so <see cref="RawSpan"/> is its text: <c>0x10</c> for
/// an integer, <c>~</c> for a null, and nothing for a value that is left out. <see cref="GetString"/> is for a
/// string, whose text can differ from how it is written, as <c>"a\tb"</c> does.
/// <para>
/// A value belongs to the read it came from. Once its reader has read again or been disposed, reading the value
/// throws, from the <c>TryGet</c> methods too. Comparing it with another value does not.
/// </para>
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly struct NanoYamlValue : IEquatable<NanoYamlValue>
{
    private readonly NanoYamlReader? _reader;
    private readonly int _index;
    private readonly int _version;

    internal NanoYamlValue(NanoYamlReader reader, int index, int version)
    {
        _reader = reader;
        _index = index;
        _version = version;
    }

    /// <summary>The kind of value, or <see cref="NanoYamlType.Undefined"/> when there is none.</summary>
    public NanoYamlType Type => _reader is null ? NanoYamlType.Undefined : (NanoYamlType)Node.Type;

    /// <summary>How a scalar is written. <see cref="NanoYamlScalarStyle.Plain"/> for anything else.</summary>
    public NanoYamlScalarStyle ScalarStyle =>
        _reader is null ? NanoYamlScalarStyle.Plain : (NanoYamlScalarStyle)Node.Style;

    /// <summary>Whether the value is a null, a boolean, a number or a string, and so neither a collection nor an alias.</summary>
    public bool IsScalar =>
        Type
            is NanoYamlType.Null
                or NanoYamlType.Boolean
                or NanoYamlType.Integer
                or NanoYamlType.Float
                or NanoYamlType.String;

    /// <summary>The index of the value's first character in the document.</summary>
    public int Start => Node.Start;

    /// <summary>The index after the value's last character in the document.</summary>
    public int End => Node.End;

    /// <summary>The value as the document writes it.</summary>
    public ReadOnlySpan<char> RawSpan
    {
        get
        {
            ref readonly NanoYamlReader.Node node = ref Node;
            return Reader.Source.AsSpan(node.Start, node.End - node.Start);
        }
    }

    /// <summary>The number of items in a sequence or entries in a mapping, and 0 for anything else.</summary>
    public int Count
    {
        get
        {
            if (_reader is null)
            {
                return 0;
            }

            ref readonly NanoYamlReader.Node node = ref Node;
            return node.Type is (byte)NanoYamlType.Mapping or (byte)NanoYamlType.Sequence ? node.Payload : 0;
        }
    }

    /// <summary>Whether the value has an anchor, such as <c>&amp;name</c>.</summary>
    public bool HasAnchor => _reader is not null && _reader.GetAnchor(in Node).Length > 0;

    /// <summary>The name of the value's anchor, or null.</summary>
    public string? Anchor => HasAnchor ? Reader.GetAnchor(in Node).ToString() : null;

    /// <summary>The index of the <c>&amp;</c> of the value's anchor in the document, or -1 when it has no anchor.</summary>
    public int AnchorStart => _reader is null ? -1 : _reader.GetAnchorStart(in Node);

    /// <summary>Whether the value has a tag, such as <c>!!str</c> or the non-specific <c>!</c>.</summary>
    public bool HasTag => _reader is not null && _reader.GetTag(in Node).Length > 0;

    /// <summary>The value's tag as the document writes it, or null. The reader does not apply it.</summary>
    public string? Tag => HasTag ? Reader.GetTag(in Node).ToString() : null;

    /// <summary>The index of the <c>!</c> of the value's tag in the document, or -1 when it has no tag.</summary>
    public int TagStart => _reader is null ? -1 : _reader.GetTagStart(in Node);

    /// <summary>The text of a string, with its escapes read and its lines folded.</summary>
    public string GetString() => GetStringSpan().ToString();

    /// <summary>
    /// The text of a string, with its escapes read and its lines folded. The span is only valid until the reader
    /// reads again or is disposed.
    /// </summary>
    public ReadOnlySpan<char> GetStringSpan() =>
        Type == NanoYamlType.String ? Reader.GetText(in Node) : throw NotA(NanoYamlType.String);

    /// <summary>The text of a string, with its escapes read. False when the value is not a string.</summary>
    public bool TryGetString(out string value)
    {
        if (Type == NanoYamlType.String)
        {
            value = Reader.GetText(in Node).ToString();
            return true;
        }

        value = string.Empty;
        return false;
    }

    /// <summary>Whether the value is a string with this text.</summary>
    public bool StringEquals(string text) => StringEquals(text.AsSpan());

    /// <inheritdoc cref="StringEquals(string)"/>
    public bool StringEquals(ReadOnlySpan<char> text) =>
        Type == NanoYamlType.String && Reader.GetText(in Node).SequenceEqual(text);

    /// <summary>The value of a boolean. Throws when the value is not a boolean.</summary>
    public bool GetBool() => TryGetBool(out bool value) ? value : throw NotA(NanoYamlType.Boolean);

    /// <summary>The value of a boolean. False when the value is not a boolean.</summary>
    public bool TryGetBool(out bool value)
    {
        if (Type == NanoYamlType.Boolean)
        {
            value = Reader.GetText(in Node)[0] is 't' or 'T';
            return true;
        }

        value = false;
        return false;
    }

    /// <summary>The value of an integer or a float.</summary>
    public double GetNumber() => TryGetDouble(out double value) ? value : throw NotA(NanoYamlType.Float);

    /// <summary>The value of an integer or a float as a double. False when the value is neither.</summary>
    public bool TryGetDouble(out double value)
    {
        if (Type is NanoYamlType.Float or NanoYamlType.Integer)
        {
            return NanoYamlCoreSchema.TryParseDouble(Reader.GetText(in Node), out value);
        }

        value = 0;
        return false;
    }

    /// <summary>The value of an integer, when an int holds it.</summary>
    public bool TryGetInt32(out int value)
    {
        if (Type == NanoYamlType.Integer)
        {
            return NanoYamlCoreSchema.TryParseInt32(Reader.GetText(in Node), out value);
        }

        value = 0;
        return false;
    }

    /// <summary>The value of an integer, when a long holds it.</summary>
    public bool TryGetInt64(out long value)
    {
        if (Type == NanoYamlType.Integer)
        {
            return NanoYamlCoreSchema.TryParseInt64(Reader.GetText(in Node), out value);
        }

        value = 0;
        return false;
    }

    /// <summary>The items of a sequence. Nothing when the value is not a sequence.</summary>
    public NanoYamlArrayEnumerator EnumerateArray() =>
        Type == NanoYamlType.Sequence ? new NanoYamlArrayEnumerator(Reader, _version, Node.First) : default;

    /// <summary>The entries of a mapping. Nothing when the value is not a mapping.</summary>
    public NanoYamlObjectEnumerator EnumerateObject() =>
        Type == NanoYamlType.Mapping ? new NanoYamlObjectEnumerator(Reader, _version, Node.First) : default;

    /// <summary>
    /// The value of the entry whose key is a scalar with this text. Of type <see cref="NanoYamlType.Undefined"/>
    /// when there is no such entry, or when this is not a mapping. The last match when a reader that allows
    /// duplicate keys has read one twice.
    /// </summary>
    public NanoYamlValue GetProperty(string propertyName) => Property(propertyName.AsSpan(), ignoreCase: false);

    /// <inheritdoc cref="GetProperty(string)"/>
    public NanoYamlValue GetProperty(ReadOnlySpan<char> propertyName) => Property(propertyName, ignoreCase: false);

    /// <summary><see cref="GetProperty(string)"/>, ignoring case.</summary>
    public NanoYamlValue GetPropertyIgnoreCase(string propertyName) =>
        Property(propertyName.AsSpan(), ignoreCase: true);

    /// <inheritdoc cref="GetPropertyIgnoreCase(string)"/>
    public NanoYamlValue GetPropertyIgnoreCase(ReadOnlySpan<char> propertyName) =>
        Property(propertyName, ignoreCase: true);

    /// <summary>The value as the document writes it, and nothing when there is no value.</summary>
    public override string ToString() => _reader is null ? string.Empty : RawSpan.ToString();

    /// <summary>Whether both are the same value of the same read, not whether they hold equal YAML.</summary>
    public static bool operator ==(NanoYamlValue left, NanoYamlValue right) => left.Equals(right);

    /// <summary>Whether the two are not the same value of the same read.</summary>
    public static bool operator !=(NanoYamlValue left, NanoYamlValue right) => !left.Equals(right);

    /// <summary>Whether both are the same value of the same read, not whether they hold equal YAML.</summary>
    public bool Equals(NanoYamlValue other) =>
        ReferenceEquals(_reader, other._reader) && _index == other._index && _version == other._version;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NanoYamlValue other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        unchecked
        {
            return ((_reader?.GetHashCode() ?? 0) * 397) ^ (_index * 31) ^ _version;
        }
    }

    private NanoYamlReader Reader => _reader ?? throw new InvalidOperationException("The value is undefined.");

    private ref readonly NanoYamlReader.Node Node => ref Reader.GetNode(_index, _version);

    private NanoYamlValue Property(ReadOnlySpan<char> name, bool ignoreCase)
    {
        if (_reader is null)
        {
            return default;
        }

        int index = _reader.FindProperty(_index, _version, name, ignoreCase);
        return index < 0 ? default : new NanoYamlValue(_reader, index, _version);
    }

    private InvalidOperationException NotA(NanoYamlType type) => new($"The value is {Type}, not {type}.");
}

/// <summary>An entry of a mapping.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly struct NanoYamlProperty : IEquatable<NanoYamlProperty>
{
    internal NanoYamlProperty(NanoYamlValue key, NanoYamlValue value)
    {
        Key = key;
        Value = value;
    }

    /// <summary>The entry's key, which in YAML can be any value, though it is nearly always a scalar.</summary>
    public NanoYamlValue Key { get; }

    /// <summary>The value.</summary>
    public NanoYamlValue Value { get; }

    /// <summary>The text of a key that is a string, and any other key as the document writes it.</summary>
    public string Name => NameSpan.ToString();

    /// <summary>
    /// The text of a key that is a string, and any other key as the document writes it. The span is only valid
    /// until the reader reads again or is disposed.
    /// </summary>
    public ReadOnlySpan<char> NameSpan => Key.Type == NanoYamlType.String ? Key.GetStringSpan() : Key.RawSpan;

    /// <summary>Whether the key is a scalar with this text, as <see cref="NanoYamlValue.GetProperty(string)"/> asks.</summary>
    public bool IsPropertyName(ReadOnlySpan<char> propertyName) => Key.IsScalar && NameSpan.SequenceEqual(propertyName);

    /// <summary>Whether the key is a scalar with this text, ignoring case.</summary>
    public bool IsPropertyNameIgnoreCase(ReadOnlySpan<char> propertyName) =>
        Key.IsScalar && NameSpan.Equals(propertyName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether both are the same entry of the same read.</summary>
    public static bool operator ==(NanoYamlProperty left, NanoYamlProperty right) => left.Equals(right);

    /// <summary>Whether the two are not the same entry of the same read.</summary>
    public static bool operator !=(NanoYamlProperty left, NanoYamlProperty right) => !left.Equals(right);

    /// <summary>Whether both are the same entry of the same read.</summary>
    public bool Equals(NanoYamlProperty other) => Key.Equals(other.Key) && Value.Equals(other.Value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NanoYamlProperty other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Key.GetHashCode();
}

/// <summary>Walks the items of a sequence without allocating. Use it in a <c>foreach</c>.</summary>
[SuppressMessage(
    "Performance",
    "CA1815:Override equals and operator equals on value types",
    Justification = "An enumerator is not compared."
)]
[SuppressMessage(
    "Naming",
    "CA1710:Identifiers should have correct suffix",
    Justification = "It is its own enumerator, so that a foreach does not allocate."
)]
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
struct NanoYamlArrayEnumerator : IEnumerable<NanoYamlValue>, IEnumerator<NanoYamlValue>
{
    private readonly NanoYamlReader? _reader;
    private readonly int _version;
    private readonly int _first;
    private int _next;
    private int _current;

    internal NanoYamlArrayEnumerator(NanoYamlReader reader, int version, int first)
    {
        _reader = reader;
        _version = version;
        _first = first;
        _next = first;
        _current = -1;
    }

    /// <summary>The item the enumeration is at. Throws before the first <see cref="MoveNext"/>.</summary>
    public readonly NanoYamlValue Current =>
        _reader is null || _current < 0
            ? throw new InvalidOperationException("The enumeration has not started.")
            : new NanoYamlValue(_reader, _current, _version);

    readonly object IEnumerator.Current => Current;

    /// <summary>An enumerator at the start, which leaves this one where it is.</summary>
    public readonly NanoYamlArrayEnumerator GetEnumerator()
    {
        NanoYamlArrayEnumerator fromTheStart = this;
        fromTheStart.Reset();
        return fromTheStart;
    }

    readonly IEnumerator<NanoYamlValue> IEnumerable<NanoYamlValue>.GetEnumerator() => GetEnumerator();

    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool MoveNext()
    {
        if (_reader is null || _next < 0)
        {
            return false;
        }

        _current = _next;
        _next = _reader.GetNode(_current, _version).Next;
        return true;
    }

    /// <inheritdoc />
    public void Reset()
    {
        _next = _first;
        _current = -1;
    }

    /// <inheritdoc />
    public readonly void Dispose() { }
}

/// <summary>Walks the entries of a mapping without allocating. Use it in a <c>foreach</c>.</summary>
[SuppressMessage(
    "Performance",
    "CA1815:Override equals and operator equals on value types",
    Justification = "An enumerator is not compared."
)]
[SuppressMessage(
    "Naming",
    "CA1710:Identifiers should have correct suffix",
    Justification = "It is its own enumerator, so that a foreach does not allocate."
)]
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
struct NanoYamlObjectEnumerator : IEnumerable<NanoYamlProperty>, IEnumerator<NanoYamlProperty>
{
    private readonly NanoYamlReader? _reader;
    private readonly int _version;
    private readonly int _first;
    private int _next;
    private int _key;
    private int _value;

    internal NanoYamlObjectEnumerator(NanoYamlReader reader, int version, int first)
    {
        _reader = reader;
        _version = version;
        _first = first;
        _next = first;
        _key = -1;
        _value = -1;
    }

    /// <summary>The entry the enumeration is at. Throws before the first <see cref="MoveNext"/>.</summary>
    public readonly NanoYamlProperty Current =>
        _reader is null || _key < 0
            ? throw new InvalidOperationException("The enumeration has not started.")
            : new NanoYamlProperty(
                new NanoYamlValue(_reader, _key, _version),
                new NanoYamlValue(_reader, _value, _version)
            );

    readonly object IEnumerator.Current => Current;

    /// <summary>An enumerator at the start, which leaves this one where it is.</summary>
    public readonly NanoYamlObjectEnumerator GetEnumerator()
    {
        NanoYamlObjectEnumerator fromTheStart = this;
        fromTheStart.Reset();
        return fromTheStart;
    }

    readonly IEnumerator<NanoYamlProperty> IEnumerable<NanoYamlProperty>.GetEnumerator() => GetEnumerator();

    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool MoveNext()
    {
        if (_reader is null || _next < 0)
        {
            return false;
        }

        // An entry is its key and then its value.
        _key = _next;
        _value = _reader.GetNode(_key, _version).Next;
        _next = _reader.GetNode(_value, _version).Next;
        return true;
    }

    /// <inheritdoc />
    public void Reset()
    {
        _next = _first;
        _key = -1;
        _value = -1;
    }

    /// <inheritdoc />
    public readonly void Dispose() { }
}
