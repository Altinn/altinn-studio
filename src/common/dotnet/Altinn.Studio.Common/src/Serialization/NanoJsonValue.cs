using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Serialization;

/// <summary>The kinds of value in a JSON document.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum NanoJsonType
{
    /// <summary>No value: a property that is not there, or a default <see cref="NanoJsonValue"/>.</summary>
    Undefined,

    /// <summary><c>null</c>.</summary>
    Null,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Boolean,

    /// <summary>A string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches JSON terminology.")]
    String,

    /// <summary>A number.</summary>
    Number,

    /// <summary>An object.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches JSON terminology.")]
    Object,

    /// <summary>An array.</summary>
    Array,
}

/// <summary>
/// A value in a document that a <see cref="NanoJsonReader"/> has read. The reader has checked the whole document,
/// so nothing here fails because of what the document says: looking up a property that is not there gives a value
/// of type <see cref="NanoJsonType.Undefined"/>, and enumerating what is not an array or object gives nothing.
/// Asking a value for a type it does not have throws, which the <c>TryGet</c> methods avoid.
/// </summary>
/// <remarks>
/// A value belongs to the read it came from. Once its reader has read again or been disposed, reading the value
/// throws, from the <c>TryGet</c> methods too. Comparing it with another value does not.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly struct NanoJsonValue : IEquatable<NanoJsonValue>
{
    private readonly NanoJsonReader? _reader;
    private readonly int _index;
    private readonly int _version;

    internal NanoJsonValue(NanoJsonReader reader, int index, int version)
    {
        _reader = reader;
        _index = index;
        _version = version;
    }

    /// <summary>The kind of value, or <see cref="NanoJsonType.Undefined"/> when there is none.</summary>
    public NanoJsonType Type => _reader is null ? NanoJsonType.Undefined : (NanoJsonType)Node.Type;

    /// <summary>The index of the value's first character in the document.</summary>
    public int Start => Node.Start;

    /// <summary>The index after the value's last character in the document.</summary>
    public int End => Node.End;

    /// <summary>The value as the document writes it.</summary>
    public ReadOnlySpan<char> RawSpan
    {
        get
        {
            ref readonly NanoJsonReader.Node node = ref Node;
            return Reader.Source.AsSpan(node.Start, node.End - node.Start);
        }
    }

    /// <summary>The number of items in an array or properties in an object, and 0 for anything else.</summary>
    public int Count
    {
        get
        {
            if (_reader is null)
            {
                return 0;
            }

            ref readonly NanoJsonReader.Node node = ref Node;
            return node.Type is (byte)NanoJsonType.Array or (byte)NanoJsonType.Object ? node.Payload : 0;
        }
    }

    /// <summary>The text of a string, with its escapes read.</summary>
    public string GetString() => Text(NanoJsonType.String).ToString();

    /// <summary>
    /// The text of a string, with its escapes read. The span is only valid until the reader reads again or is
    /// disposed.
    /// </summary>
    public ReadOnlySpan<char> GetStringSpan() => Text(NanoJsonType.String);

    /// <summary>The text of a string, with its escapes read. False when the value is not a string.</summary>
    public bool TryGetString(out string value)
    {
        if (Type == NanoJsonType.String)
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
        Type == NanoJsonType.String && Reader.GetText(in Node).SequenceEqual(text);

    /// <summary>The value of a boolean. Throws when the value is not a boolean.</summary>
    public bool GetBool() => TryGetBool(out bool value) ? value : throw NotA(NanoJsonType.Boolean);

    /// <summary>The value of a boolean. False when the value is not a boolean.</summary>
    public bool TryGetBool(out bool value)
    {
        if (Type == NanoJsonType.Boolean)
        {
            value = (Node.Flags & NanoJsonReader.FlagTrue) != 0;
            return true;
        }

        value = false;
        return false;
    }

    /// <summary>The value of a number as a double. Throws when the value is not a number.</summary>
    public double GetNumber() => TryGetDouble(out double value) ? value : throw NotA(NanoJsonType.Number);

    /// <summary>The value of a number as a double. False when the value is not a number.</summary>
    public bool TryGetDouble(out double value)
    {
        if (Type != NanoJsonType.Number)
        {
            value = 0;
            return false;
        }

        value = NanoNumbers.ParseDouble(RawSpan);
        return true;
    }

    /// <summary>The value of a number written without a fraction or an exponent, when an int holds it.</summary>
    public bool TryGetInt32(out int value)
    {
        if (TryGetInt64(out long number) && number is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)number;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>The value of a number written without a fraction or an exponent, when a long holds it.</summary>
    public bool TryGetInt64(out long value)
    {
        if (Type == NanoJsonType.Number && (Node.Flags & NanoJsonReader.FlagInteger) != 0)
        {
            return NanoNumbers.TryParseInt64(RawSpan, out value);
        }

        value = 0;
        return false;
    }

    /// <summary>The items of an array. Nothing when the value is not an array.</summary>
    public NanoJsonArrayEnumerator EnumerateArray() =>
        Type == NanoJsonType.Array ? new NanoJsonArrayEnumerator(Reader, _version, _index + 1, Node.Next) : default;

    /// <summary>The properties of an object. Nothing when the value is not an object.</summary>
    public NanoJsonObjectEnumerator EnumerateObject() =>
        Type == NanoJsonType.Object ? new NanoJsonObjectEnumerator(Reader, _version, _index + 1, Node.Next) : default;

    /// <summary>
    /// The value of the property with this name. Of type <see cref="NanoJsonType.Undefined"/> when there is no
    /// such property, or when this is not an object. The last match when a name is there twice, because
    /// <c>System.Text.Json</c> lets a later property replace an earlier one.
    /// </summary>
    public NanoJsonValue GetProperty(string propertyName) => Property(propertyName.AsSpan(), ignoreCase: false);

    /// <inheritdoc cref="GetProperty(string)"/>
    public NanoJsonValue GetProperty(ReadOnlySpan<char> propertyName) => Property(propertyName, ignoreCase: false);

    /// <summary>
    /// <see cref="GetProperty(string)"/>, ignoring case as <c>System.Text.Json</c> does with
    /// <c>PropertyNameCaseInsensitive</c>. Use it for a document that is deserialized that way, so that the same
    /// properties are found.
    /// </summary>
    public NanoJsonValue GetPropertyIgnoreCase(string propertyName) =>
        Property(propertyName.AsSpan(), ignoreCase: true);

    /// <inheritdoc cref="GetPropertyIgnoreCase(string)"/>
    public NanoJsonValue GetPropertyIgnoreCase(ReadOnlySpan<char> propertyName) =>
        Property(propertyName, ignoreCase: true);

    /// <summary>The value as the document writes it, and nothing when there is no value.</summary>
    public override string ToString() => _reader is null ? string.Empty : RawSpan.ToString();

    /// <summary>Whether both are the same value of the same read, not whether they hold equal JSON.</summary>
    public static bool operator ==(NanoJsonValue left, NanoJsonValue right) => left.Equals(right);

    /// <summary>Whether the two are not the same value of the same read.</summary>
    public static bool operator !=(NanoJsonValue left, NanoJsonValue right) => !left.Equals(right);

    /// <summary>Whether both are the same value of the same read, not whether they hold equal JSON.</summary>
    public bool Equals(NanoJsonValue other) =>
        ReferenceEquals(_reader, other._reader) && _index == other._index && _version == other._version;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NanoJsonValue other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        unchecked
        {
            return ((_reader?.GetHashCode() ?? 0) * 397) ^ (_index * 31) ^ _version;
        }
    }

    // The document from the start of this value to the end of a later one.
    internal string SourceThrough(NanoJsonValue last) =>
        _reader is null ? string.Empty : Reader.Source.Substring(Node.Start, last.End - Node.Start);

    private NanoJsonReader Reader => _reader ?? throw new InvalidOperationException("The value is undefined.");

    private ref readonly NanoJsonReader.Node Node => ref Reader.GetNode(_index, _version);

    private NanoJsonValue Property(ReadOnlySpan<char> name, bool ignoreCase)
    {
        if (_reader is null)
        {
            return default;
        }

        int index = _reader.FindProperty(_index, _version, name, ignoreCase);
        return index < 0 ? default : new NanoJsonValue(_reader, index, _version);
    }

    private ReadOnlySpan<char> Text(NanoJsonType type) => Type == type ? Reader.GetText(in Node) : throw NotA(type);

    private InvalidOperationException NotA(NanoJsonType type) => new($"The value is {Type}, not {type}.");
}

/// <summary>A property of an object.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly struct NanoJsonProperty : IEquatable<NanoJsonProperty>
{
    internal NanoJsonProperty(NanoJsonValue key, NanoJsonValue value)
    {
        Key = key;
        Value = value;
    }

    /// <summary>The property's name as a value, which is a string and has its place in the document.</summary>
    public NanoJsonValue Key { get; }

    /// <summary>The value.</summary>
    public NanoJsonValue Value { get; }

    /// <summary>The property's name, with its escapes read.</summary>
    public string Name => Key.GetString();

    /// <summary>
    /// The property's name, with its escapes read. The span is only valid until the reader reads again or is
    /// disposed.
    /// </summary>
    public ReadOnlySpan<char> NameSpan => Key.GetStringSpan();

    /// <summary>Whether the property has this name.</summary>
    public bool IsPropertyName(ReadOnlySpan<char> propertyName) => Key.StringEquals(propertyName);

    /// <summary>Whether the property has this name, ignoring case.</summary>
    public bool IsPropertyNameIgnoreCase(ReadOnlySpan<char> propertyName) =>
        Key.GetStringSpan().Equals(propertyName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The property as the document writes it.</summary>
    public override string ToString() => Key.SourceThrough(Value);

    /// <summary>Whether both are the same entry of the same read.</summary>
    public static bool operator ==(NanoJsonProperty left, NanoJsonProperty right) => left.Equals(right);

    /// <summary>Whether the two are not the same entry of the same read.</summary>
    public static bool operator !=(NanoJsonProperty left, NanoJsonProperty right) => !left.Equals(right);

    /// <summary>Whether both are the same entry of the same read.</summary>
    public bool Equals(NanoJsonProperty other) => Key.Equals(other.Key) && Value.Equals(other.Value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NanoJsonProperty other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Key.GetHashCode();
}

/// <summary>Walks the items of an array without allocating. Use it in a <c>foreach</c>.</summary>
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
struct NanoJsonArrayEnumerator : IEnumerable<NanoJsonValue>, IEnumerator<NanoJsonValue>
{
    private readonly NanoJsonReader? _reader;
    private readonly int _version;
    private readonly int _first;
    private readonly int _end;
    private int _next;
    private int _current;

    internal NanoJsonArrayEnumerator(NanoJsonReader reader, int version, int first, int end)
    {
        _reader = reader;
        _version = version;
        _first = first;
        _end = end;
        _next = first;
        _current = -1;
    }

    /// <summary>The item the enumeration is at. Throws before the first <see cref="MoveNext"/>.</summary>
    public readonly NanoJsonValue Current =>
        _reader is null || _current < 0
            ? throw new InvalidOperationException("The enumeration has not started.")
            : new NanoJsonValue(_reader, _current, _version);

    readonly object IEnumerator.Current => Current;

    /// <summary>An enumerator at the start, which leaves this one where it is.</summary>
    public readonly NanoJsonArrayEnumerator GetEnumerator()
    {
        NanoJsonArrayEnumerator fromTheStart = this;
        fromTheStart.Reset();
        return fromTheStart;
    }

    readonly IEnumerator<NanoJsonValue> IEnumerable<NanoJsonValue>.GetEnumerator() => GetEnumerator();

    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool MoveNext()
    {
        if (_reader is null || _next >= _end)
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

/// <summary>Walks the properties of an object without allocating. Use it in a <c>foreach</c>.</summary>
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
struct NanoJsonObjectEnumerator : IEnumerable<NanoJsonProperty>, IEnumerator<NanoJsonProperty>
{
    private readonly NanoJsonReader? _reader;
    private readonly int _version;
    private readonly int _first;
    private readonly int _end;
    private int _next;
    private int _current;

    internal NanoJsonObjectEnumerator(NanoJsonReader reader, int version, int first, int end)
    {
        _reader = reader;
        _version = version;
        _first = first;
        _end = end;
        _next = first;
        _current = -1;
    }

    /// <summary>The entry the enumeration is at. Throws before the first <see cref="MoveNext"/>.</summary>
    public readonly NanoJsonProperty Current =>
        _reader is null || _current < 0
            ? throw new InvalidOperationException("The enumeration has not started.")
            : new NanoJsonProperty(
                new NanoJsonValue(_reader, _current, _version),
                new NanoJsonValue(_reader, _current + 1, _version)
            );

    readonly object IEnumerator.Current => Current;

    /// <summary>An enumerator at the start, which leaves this one where it is.</summary>
    public readonly NanoJsonObjectEnumerator GetEnumerator()
    {
        NanoJsonObjectEnumerator fromTheStart = this;
        fromTheStart.Reset();
        return fromTheStart;
    }

    readonly IEnumerator<NanoJsonProperty> IEnumerable<NanoJsonProperty>.GetEnumerator() => GetEnumerator();

    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool MoveNext()
    {
        if (_reader is null || _next >= _end)
        {
            return false;
        }

        // A property is its name and then its value.
        _current = _next;
        _next = _reader.GetNode(_current + 1, _version).Next;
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
