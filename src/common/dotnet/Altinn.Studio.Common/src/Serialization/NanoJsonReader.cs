using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class JsonReadOptions
{
    public const int DefaultMaxDepth = 64;

    public static JsonReadOptions Lenient { get; } =
        new(allowTrailingCommas: true, allowDuplicateProperties: true, allowTrailingContent: true);

    public static JsonReadOptions Strict { get; } =
        new(allowTrailingCommas: false, allowDuplicateProperties: false, allowTrailingContent: false);

    public JsonReadOptions(
        bool allowTrailingCommas = true,
        bool allowDuplicateProperties = true,
        bool allowTrailingContent = true,
        int maxDepth = DefaultMaxDepth
    )
    {
        if (maxDepth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be at least 1.");
        }

        AllowTrailingCommas = allowTrailingCommas;
        AllowDuplicateProperties = allowDuplicateProperties;
        AllowTrailingContent = allowTrailingContent;
        MaxDepth = maxDepth;
    }

    public bool AllowTrailingCommas { get; }
    public bool AllowDuplicateProperties { get; }
    public bool AllowTrailingContent { get; }
    public int MaxDepth { get; }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum JsonType
{
    Error,
    Null,
    Boolean,

    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches JSON terminology.")]
    String,
    Number,

    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches JSON terminology.")]
    Object,
    Array,
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class NanoJsonException : Exception
{
    public int StartIndex { get; }
    public int? EndIndex { get; }

    public string FullJson { get; }

    public NanoJsonException()
    {
        FullJson = string.Empty;
    }

    public NanoJsonException(string message)
        : base(message)
    {
        FullJson = string.Empty;
    }

    public NanoJsonException(string message, Exception innerException)
        : base(message, innerException)
    {
        FullJson = string.Empty;
    }

    public NanoJsonException(string message, string fullJson, int startIndex, int? endIndex)
        : base(FormatMessage(message, fullJson, startIndex, endIndex))
    {
        StartIndex = startIndex;
        EndIndex = endIndex;
        FullJson = fullJson;
    }

    private static string FormatMessage(string message, string fullJson, int startIndex, int? endIndex)
    {
        var sb = new StringBuilder();
        sb.Append(message);
        sb.Append(" at index ");
        sb.Append(startIndex);
        if (endIndex.HasValue)
        {
            sb.Append(" to ");
            sb.Append(endIndex.Value);
        }

        sb.AppendLine();

        var firstVisibleIndex = Math.Max(0, startIndex - 20);
        var displayLength = Math.Min(80, fullJson.Length - firstVisibleIndex);
        var snippet = GetMonospaceString(fullJson.Substring(firstVisibleIndex, displayLength));
        sb.AppendLine(snippet);
        sb.Append(' ', startIndex - firstVisibleIndex);
        sb.Append('^');
        if (endIndex.HasValue)
        {
            sb.Append('~', endIndex.Value - startIndex);
        }

        sb.AppendLine();

        return sb.ToString();
    }

    private static string GetMonospaceString(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            // Display newlines as ␤ and carriage returns as ␍
            if (c == '\n')
                sb.Append('\u2424'); // ␤
            else if (c == '\r')
                sb.Append('\u240D'); // ␍
            else if (char.IsLetterOrDigit(c) || char.IsPunctuation(c) || char.IsSymbol(c))
                // Accept letters, digits, punctuation and symbols as is
                sb.Append(c);
            else if (char.IsWhiteSpace(c))
                // Replace whitespace with space
                sb.Append(' ');
            else
                // Replace other characters with unicode replacement character �
                sb.Append('\uFFFD');
        }
        return sb.ToString();
    }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
class JsonValue
{
    public string FullJson { get; }
    public JsonType Type { get; }
    public int Start { get; }

    private readonly JsonReadOptions _options;
    private readonly int _depth;
    private int? _end;

    public int End
    {
        get
        {
            if (_end.HasValue)
            {
                return _end.Value;
            }

            switch (Type)
            {
                case JsonType.Array:
                    foreach (var _ in GetArrayValues())
                    {
                        // Iterate through all array values to find the end
                    }
                    return _end ?? throw new InvalidOperationException("End was not set after reading array");
                case JsonType.Object:
                    foreach (var _ in GetObjectValues())
                    {
                        // Iterate through all object values to find the end
                    }
                    return _end ?? throw new InvalidOperationException("End was not set after reading object");
                default:
                    // End should be set at parse time for other types
                    throw new InvalidOperationException("End was not set at parse time");
            }
        }
    }

    public ReadOnlySpan<char> InnerJson => _end.HasValue ? FullJson.AsSpan().Slice(Start, _end.Value - Start) : default;

    public JsonValue(JsonType type, string fullJson, int start, int? end)
        : this(type, fullJson, start, end, JsonReadOptions.Lenient, 0) { }

    internal JsonValue(JsonType type, string fullJson, int start, int? end, JsonReadOptions options, int depth)
    {
        if (type is not (JsonType.Array or JsonType.Object))
        {
            Debug.Assert(end is not null);
        }
        Type = type;
        FullJson = fullJson;
        Start = start;
        _end = end;
        _options = options;
        _depth = depth;
    }

    public static JsonValue Parse(string json)
    {
        return JsonReader.ReadNextValue(json, 0);
    }

    public static JsonValue Parse(string json, JsonReadOptions options)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(options);
#else
        if (json is null)
        {
            throw new ArgumentNullException(nameof(json));
        }

        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }
#endif

        var root = JsonReader.ReadNextValue(json, 0, options, 0);
        if (!options.AllowDuplicateProperties || !options.AllowTrailingCommas || !options.AllowTrailingContent)
        {
            JsonReader.ValidateTree(root, options);
            if (!options.AllowTrailingContent)
            {
                int pos = root.End;
                while (pos < json.Length && char.IsWhiteSpace(json, pos))
                {
                    pos++;
                }

                if (pos < json.Length)
                {
                    throw new NanoJsonException($"Unexpected trailing character '{json[pos]}'", json, pos, null);
                }
            }
        }

        return root;
    }

    public override string ToString() => InnerJson.ToString();

    public string GetString()
    {
        var stringSpan = GetStringSpan();
        Span<char> buffer =
            InnerJson.Length < 1000 ? stackalloc char[stringSpan.Length] : new char[stringSpan.Length].AsSpan();
        if (JsonReader.WriteStringToBuffer(stringSpan, buffer, out int charsWritten))
        {
            return buffer.Slice(0, charsWritten).ToString();
        }

        throw new NanoJsonException("Invalid string", FullJson, Start, End);
    }

    public ReadOnlySpan<char> GetStringSpan()
    {
        Debug.Assert(Type == JsonType.String);
        Debug.Assert(InnerJson[0] == '"');
        Debug.Assert(InnerJson[InnerJson.Length - 1] == '"');
        return InnerJson.Slice(1, InnerJson.Length - 2); // remove surrounding quotes
    }

    public bool StringEquals(ReadOnlySpan<char> s)
    {
        return JsonReader.CompareStringWithBuffer(s, GetStringSpan());
    }

    public bool GetBool()
    {
        Debug.Assert(Type == JsonType.Boolean);
        // Verification of false done at parse time.
        return InnerJson[0] == 't';
    }

    public double GetNumber()
    {
        Debug.Assert(Type == JsonType.Number);
        if (double.TryParse(
#if NET8_0_OR_GREATER
                InnerJson,
#else
                // netStandard2.0 does not support TryParse for double with ReadOnlySpan<char>
                InnerJson.ToString(),
#endif
                NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }
        throw new NanoJsonException($"Could not parse number {InnerJson.ToString()}", FullJson, Start, End);
    }

    public bool TryGetInt32(out int value)
    {
        value = 0;
        if (Type != JsonType.Number || !JsonReader.IsValidJsonInteger(InnerJson))
        {
            return false;
        }

        return int.TryParse(
#if NET8_0_OR_GREATER
            InnerJson,
#else
            InnerJson.ToString(),
#endif
            NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public bool TryGetInt64(out long value)
    {
        value = 0;
        if (Type != JsonType.Number || !JsonReader.IsValidJsonInteger(InnerJson))
        {
            return false;
        }

        return long.TryParse(
#if NET8_0_OR_GREATER
            InnerJson,
#else
            InnerJson.ToString(),
#endif
            NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public IEnumerable<JsonValue> GetArrayValues()
    {
        int currentPosition = Start;
        Debug.Assert(Type == JsonType.Array);
        Debug.Assert(FullJson[currentPosition] == '[');
        currentPosition = JsonReader.SkipWhitespace(FullJson, currentPosition + 1);
        if (FullJson[currentPosition] == ']')
        {
            _end = currentPosition + 1;
            yield break;
        }

        while (true)
        {
            var item = JsonReader.ReadNextValue(FullJson, currentPosition, _options, _depth + 1);
            yield return item;
            currentPosition = JsonReader.SkipWhitespace(FullJson, item.End);
            char sep = FullJson[currentPosition];
            if (sep == ',')
            {
                int commaPosition = currentPosition;
                // Check for trailing comma
                currentPosition = JsonReader.SkipWhitespace(FullJson, currentPosition + 1);
                if (FullJson[currentPosition] == ']')
                {
                    if (!_options.AllowTrailingCommas)
                    {
                        throw new NanoJsonException("Trailing comma is not allowed", FullJson, commaPosition, null);
                    }

                    _end = currentPosition + 1;
                    yield break;
                }
            }
            else if (sep == ']')
            {
                _end = currentPosition + 1;
                yield break;
            }
            else
            {
                throw new NanoJsonException("Expected comma or end of array", FullJson, currentPosition, null);
            }
        }
    }

    public IEnumerable<JsonProperty> GetObjectValues()
    {
        Debug.Assert(Type == JsonType.Object);
        int currentPosition = Start;
        Debug.Assert(FullJson[currentPosition] == '{');

        currentPosition = JsonReader.SkipWhitespace(FullJson, currentPosition + 1);
        if (FullJson[currentPosition] == '}')
        {
            _end = currentPosition + 1;
            yield break;
        }
        while (true)
        {
            var key = JsonReader.ReadNextValue(FullJson, currentPosition, _options, _depth + 1);
            if (key.Type != JsonType.String)
            {
                throw new NanoJsonException("Keys in json object must be string", FullJson, currentPosition, key.End);
            }
            currentPosition = JsonReader.SkipWhitespace(FullJson, key.End);

            if (FullJson[currentPosition] != ':')
            {
                throw new NanoJsonException("Expected colon after property name", FullJson, currentPosition, null);
            }

            var value = JsonReader.ReadNextValue(FullJson, currentPosition + 1, _options, _depth + 1);
            yield return new JsonProperty(key, value);
            currentPosition = JsonReader.SkipWhitespace(FullJson, value.End);
            char sep = FullJson[currentPosition];
            if (sep == ',')
            {
                int commaPosition = currentPosition;
                // Check for trailing comma
                currentPosition = JsonReader.SkipWhitespace(FullJson, currentPosition + 1);
                if (FullJson[currentPosition] == '}')
                {
                    if (!_options.AllowTrailingCommas)
                    {
                        throw new NanoJsonException("Trailing comma is not allowed", FullJson, commaPosition, null);
                    }

                    _end = currentPosition + 1;
                    yield break;
                }
            }
            else if (sep == '}')
            {
                _end = currentPosition + 1;
                yield break;
            }
            else
            {
                throw new NanoJsonException("Expected comma or end of object", FullJson, currentPosition, null);
            }
        }
    }

    /// <summary>
    /// Looks a property up by exact name. Takes the <b>last</b> match, because <c>System.Text.Json</c>
    /// deserializes duplicate properties last-one-wins and permits them by default
    /// (<c>AllowDuplicateProperties</c>), so that is the value the runtime will see.
    /// </summary>
    public JsonValue? GetProperty(string propertyName) =>
        GetObjectValues().LastOrDefault(item => item.IsPropertyName(propertyName.AsSpan()))?.Value;

    /// <summary>
    /// Looks a property up ignoring case, the way <c>System.Text.Json</c> does with
    /// <c>PropertyNameCaseInsensitive</c>. Use this for a document the app backend itself deserializes
    /// that way — <c>applicationmetadata.json</c> above all — so the analyzer sees the same properties
    /// the runtime will, rather than silently skipping a <c>"DataTypeId"</c> that the runtime honors.
    /// Case-only duplicates are accepted there too, and resolve last-one-wins, hence the same choice
    /// of match as <see cref="GetProperty"/>.
    /// </summary>
    public JsonValue? GetPropertyIgnoreCase(string propertyName) =>
        GetObjectValues().LastOrDefault(item => item.IsPropertyNameIgnoreCase(propertyName))?.Value;

    public class JsonProperty
    {
        private readonly JsonValue _key;

        internal JsonValue KeyValue => _key;

        public string Key => _key.GetString();
        public JsonValue Value { get; }

        public JsonProperty(JsonValue key, JsonValue value)
        {
            Debug.Assert(key.Type == JsonType.String);
            _key = key;
            Value = value;
        }

        public override string ToString() => _key.FullJson.Substring(_key.Start, Value.End - _key.Start);

        public bool IsPropertyName(ReadOnlySpan<char> propertyName) =>
            JsonReader.CompareStringWithBuffer(propertyName, _key.GetStringSpan());

        public bool IsPropertyNameIgnoreCase(string propertyName) =>
            string.Equals(Key, propertyName, StringComparison.OrdinalIgnoreCase);
    }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class JsonReader
{
    public static JsonValue ReadNextValue(string fullJson, int start) =>
        ReadNextValue(fullJson, start, JsonReadOptions.Lenient, 0);

    internal static JsonValue ReadNextValue(string fullJson, int start, JsonReadOptions options, int depth)
    {
        int pos = SkipWhitespace(fullJson, start);

        return fullJson[pos] switch
        {
            '"' => ParseString(fullJson, pos, options, depth),
            'n' => Match(fullJson, pos, "null", JsonType.Null, options, depth),
            't' => Match(fullJson, pos, "true", JsonType.Boolean, options, depth),
            'f' => Match(fullJson, pos, "false", JsonType.Boolean, options, depth),
            '-' or >= '0' and <= '9' => ParseNumber(fullJson, pos, options, depth),
            '{' => ReadObject(fullJson, pos, options, depth),
            '[' => ReadArray(fullJson, pos, options, depth),
            // End of array or object is handled by ReadObject and ReadArray, so a stray end is a syntax error.
            // ']' or '}' => new JsonValue(JsonType.Error, fullJson, start, pos),
            _ => throw new NanoJsonException($"Unexpected character '{fullJson[pos]}'", fullJson, pos, null),
        };
    }

    internal static void ValidateTree(JsonValue value, JsonReadOptions options)
    {
        switch (value.Type)
        {
            case JsonType.String:
                ValidateString(value);
                break;
            case JsonType.Number:
                if (!IsValidJsonNumber(value.InnerJson))
                {
                    throw new NanoJsonException(
                        $"Invalid json number {value.InnerJson.ToString()}",
                        value.FullJson,
                        value.Start,
                        value.End
                    );
                }

                break;
            case JsonType.Array:
                foreach (var item in value.GetArrayValues())
                {
                    ValidateTree(item, options);
                }

                break;
            case JsonType.Object:
                HashSet<string>? seen = options.AllowDuplicateProperties
                    ? null
                    : new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.GetObjectValues())
                {
                    ValidateString(property.KeyValue);
                    if (seen is not null)
                    {
                        string key = property.Key;
                        if (!seen.Add(key))
                        {
                            throw new NanoJsonException(
                                $"Duplicate property '{key}'",
                                value.FullJson,
                                property.Value.Start,
                                null
                            );
                        }
                    }

                    ValidateTree(property.Value, options);
                }

                break;
        }
    }

    internal static bool IsValidJsonInteger(ReadOnlySpan<char> span)
    {
        if (span.Length == 0)
        {
            return false;
        }

        int i = 0;
        if (span[i] == '-')
        {
            i++;
            if (i >= span.Length)
            {
                return false;
            }
        }

        if (span[i] == '0')
        {
            return i + 1 == span.Length;
        }

        if (span[i] is < '1' or > '9')
        {
            return false;
        }

        for (i++; i < span.Length; i++)
        {
            if (span[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidJsonNumber(ReadOnlySpan<char> span)
    {
        if (span.Length == 0)
        {
            return false;
        }

        int i = 0;
        if (span[i] == '-')
        {
            i++;
            if (i >= span.Length)
            {
                return false;
            }
        }

        if (span[i] == '0')
        {
            i++;
        }
        else if (span[i] is >= '1' and <= '9')
        {
            i++;
            while (i < span.Length && span[i] is >= '0' and <= '9')
            {
                i++;
            }
        }
        else
        {
            return false;
        }

        if (i < span.Length && span[i] == '.')
        {
            i++;
            if (i >= span.Length || span[i] is < '0' or > '9')
            {
                return false;
            }

            while (i < span.Length && span[i] is >= '0' and <= '9')
            {
                i++;
            }
        }

        if (i < span.Length && span[i] is 'e' or 'E')
        {
            i++;
            if (i < span.Length && span[i] is '+' or '-')
            {
                i++;
            }

            if (i >= span.Length || span[i] is < '0' or > '9')
            {
                return false;
            }

            while (i < span.Length && span[i] is >= '0' and <= '9')
            {
                i++;
            }
        }

        return i == span.Length;
    }

    private static void ValidateString(JsonValue value)
    {
        var span = value.GetStringSpan();
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] < 0x20)
            {
                throw new NanoJsonException(
                    "Unescaped control character in string",
                    value.FullJson,
                    value.Start + 1 + i,
                    null
                );
            }
        }

        _ = value.GetString();
    }

    private static JsonValue ReadArray(string fullJson, int pos, JsonReadOptions options, int depth)
    {
        Debug.Assert(fullJson[pos] == '[');
        if (depth >= options.MaxDepth)
        {
            throw new NanoJsonException($"Maximum depth of {options.MaxDepth} exceeded", fullJson, pos, null);
        }

        return new JsonValue(JsonType.Array, fullJson, pos, null, options, depth);
    }

    private static JsonValue ReadObject(string fullJson, int pos, JsonReadOptions options, int depth)
    {
        Debug.Assert(fullJson[pos] == '{');
        if (depth >= options.MaxDepth)
        {
            throw new NanoJsonException($"Maximum depth of {options.MaxDepth} exceeded", fullJson, pos, null);
        }

        return new JsonValue(JsonType.Object, fullJson, pos, null, options, depth);
    }

    private static JsonValue Match(
        string fullJson,
        int index,
        string toMatch,
        JsonType type,
        JsonReadOptions options,
        int depth
    )
    {
        if (fullJson.AsSpan().Slice(index).StartsWith(toMatch.AsSpan(), StringComparison.Ordinal))
        {
            return new JsonValue(type, fullJson, index, index + toMatch.Length, options, depth);
        }
        throw new NanoJsonException("Invalid json literal", fullJson, index, index + toMatch.Length);
    }

    private static JsonValue ParseString(string fullJson, int index, JsonReadOptions options, int depth)
    {
        int start = index;
        index++; // skip opening "
        while (index < fullJson.Length && fullJson[index] != '"')
        {
            // naive skip escape to ensure that we don't end the string at \"
            // (we use a better algorithm in WriteStringToBuffer that actually translate escape sequences to the proper characters)
            if (fullJson[index] == '\\')
                index++;
            index++;
        }
        if (index >= fullJson.Length)
        {
            throw new NanoJsonException("Unterminated string", fullJson, start, index);
        }
        return new JsonValue(JsonType.String, fullJson, start, index + 1, options, depth);
    }

    private static JsonValue ParseNumber(string fullJson, int index, JsonReadOptions options, int depth)
    {
        var nextIndex = index;
        while (nextIndex < fullJson.Length && IsNumberChar(fullJson[nextIndex]))
        {
            nextIndex++;
        }
        return new(JsonType.Number, fullJson, index, nextIndex, options, depth);
    }

    private static bool IsNumberChar(char c) => c is (>= '0' and <= '9') or '-' or '+' or '.' or 'e' or 'E';

    public static int SkipWhitespace(string fullJson, int startPosition)
    {
        int currentPosition = startPosition;

        if (currentPosition >= fullJson.Length)
        {
            throw new NanoJsonException("End of json encountered", fullJson, startPosition, null);
        }

        while (char.IsWhiteSpace(fullJson, currentPosition))
        {
            currentPosition++;
            if (currentPosition >= fullJson.Length)
            {
                throw new NanoJsonException("End of json encountered", fullJson, startPosition, currentPosition);
            }
        }

        return currentPosition;
    }

    public static bool CompareStringWithBuffer(ReadOnlySpan<char> nonEscapedString, ReadOnlySpan<char> jsonBuffer)
    {
        // Fast path: if there are no escape characters, do a direct comparison
        int backslashIndex = jsonBuffer.IndexOf('\\');
        if (backslashIndex == -1)
            return jsonBuffer.SequenceEqual(nonEscapedString);

        // Slow path: handle escape sequences
        int jsonPos = 0;
        int rawPos = 0;

        while (jsonPos < jsonBuffer.Length && rawPos < nonEscapedString.Length)
        {
            char jsonChar = jsonBuffer[jsonPos];

            if (jsonChar == '\\')
            {
                if (jsonPos + 1 >= jsonBuffer.Length)
                    return false;

                jsonPos++;
                char escaped = jsonBuffer[jsonPos];
                char unescaped = escaped switch
                {
                    '"' or '\\' or '/' => escaped,
                    'b' => '\b',
                    'f' => '\f',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'u' => // Handle Unicode escape sequences
                    jsonPos + 4 < jsonBuffer.Length && TryParseHex16(jsonBuffer.Slice(jsonPos + 1, 4), out char code)
                        ? code
                        : '\0',
                    _ => '\0',
                };

                if (unescaped == '\0')
                    return false;

                if (unescaped != nonEscapedString[rawPos])
                    return false;

                jsonPos += escaped == 'u' ? 4 : 0;
            }
            else
            {
                if (jsonChar != nonEscapedString[rawPos])
                    return false;
            }

            jsonPos++;
            rawPos++;
        }

        return rawPos == nonEscapedString.Length && jsonPos == jsonBuffer.Length;
    }

    public static bool WriteStringToBuffer(ReadOnlySpan<char> jsonString, Span<char> buffer, out int writePos)
    {
        bool success = true;
        int readPos = 0;
        writePos = 0;

        while (readPos < jsonString.Length)
        {
            if (writePos >= buffer.Length)
                throw new ArgumentException("Buffer too small");

            char c = jsonString[readPos++];

            if (c == '\\')
            {
                if (readPos >= jsonString.Length)
                    return false;

                char esc = jsonString[readPos++];
                switch (esc)
                {
                    case '"':
                    case '\\':
                    case '/':
                        buffer[writePos++] = esc;
                        break;
                    case 'b':
                        buffer[writePos++] = '\b';
                        break;
                    case 'f':
                        buffer[writePos++] = '\f';
                        break;
                    case 'n':
                        buffer[writePos++] = '\n';
                        break;
                    case 'r':
                        buffer[writePos++] = '\r';
                        break;
                    case 't':
                        buffer[writePos++] = '\t';
                        break;
                    case 'u':
                        if (
                            readPos + 4 <= jsonString.Length
                            && TryParseHex16(jsonString.Slice(readPos, 4), out char code)
                        )
                        {
                            buffer[writePos++] = code;
                            readPos += 4;
                            break;
                        }

                        success = false;
                        break;
                    default:
                        success = false;
                        break;
                }
            }
            else
            {
                buffer[writePos++] = c;
            }
        }

        return success;
    }

    private static bool TryParseHex16(ReadOnlySpan<char> hex, out char value)
    {
        int val = 0;

        for (int i = 0; i < 4; i++)
        {
            char c = hex[i];
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'A' and <= 'F' => c - 'A' + 10,
                >= 'a' and <= 'f' => c - 'a' + 10,
                _ => -1,
            };

            if (digit < 0)
            {
                value = '\0';
                return false;
            }

            val += digit << ((3 - i) * 4);
        }

        value = (char)val;

        return true;
    }
}
