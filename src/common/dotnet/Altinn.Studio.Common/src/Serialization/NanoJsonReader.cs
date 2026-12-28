using System;
using System.Globalization;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Reads a JSON document in one pass, checking all of it, and gives its values as <see cref="NanoJsonValue"/>
/// handles. A document that is not JSON is an expected outcome, so <see cref="TryRead"/> returns the problem
/// instead of throwing.
/// </summary>
/// <remarks>
/// <para>
/// The reader works in arrays it rents from the shared pool and returns when disposed. A reader that reads again
/// reuses them, so once they are large enough, a read that succeeds allocates nothing. A reader that is never
/// disposed leaks nothing: its arrays are collected instead of returned.
/// </para>
/// <para>
/// A value belongs to the read it came from. Using it after the reader has read again or been disposed throws.
/// A reader is not thread-safe.
/// </para>
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class NanoJsonReader : IDisposable
{
    /// <summary>How deep a document may nest unless the reader is told otherwise.</summary>
    public const int DefaultMaxDepth = 64;

    // A string whose text has escapes, so it is in the text buffer rather than a slice of the source.
    internal const byte FlagDecoded = 1;

    // A boolean that is true.
    internal const byte FlagTrue = 2;

    // A number with neither a fraction nor an exponent.
    internal const byte FlagInteger = 4;

    private const char LineSeparator = (char)0x2028;
    private const char ParagraphSeparator = (char)0x2029;

    internal struct Node
    {
        public int Start;
        public int End;

        // The index after this value and all that is in it. While a container is being read, its parent instead.
        public int Next;

        // A container's count of items or properties. A decoded string's offset in the text buffer.
        public int Payload;

        // A decoded string's length in the text buffer.
        public int Length;

        public byte Type;
        public byte Flags;
    }

    private readonly bool _allowTrailingCommas;
    private readonly bool _allowComments;
    private readonly bool _allowDuplicateKeys;
    private readonly int _maxDepth;

    private string _source = string.Empty;
    private Node[]? _nodes;
    private int _count;
    private char[]? _text;
    private int _textLength;
    private int[]? _scratch;
    private int _version;
    private bool _disposed;

    /// <param name="allowTrailingCommas">Whether a comma may follow the last item of an array or object.</param>
    /// <param name="allowComments">Whether <c>//</c> and <c>/* */</c> comments may stand between tokens.</param>
    /// <param name="allowDuplicateKeys">
    /// Whether an object may have a name twice. JSON does not forbid it, and <c>System.Text.Json</c> reads such an
    /// object by default, so allow it to read a document as a consumer that uses <c>System.Text.Json</c> will. The
    /// last one is then the one <see cref="NanoJsonValue.GetProperty(string)"/> finds.
    /// </param>
    /// <param name="maxDepth">How deep arrays and objects may nest.</param>
    public NanoJsonReader(
        bool allowTrailingCommas = false,
        bool allowComments = false,
        bool allowDuplicateKeys = false,
        int maxDepth = DefaultMaxDepth
    )
    {
        if (maxDepth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be at least 1.");
        }

        _allowTrailingCommas = allowTrailingCommas;
        _allowComments = allowComments;
        _allowDuplicateKeys = allowDuplicateKeys;
        _maxDepth = maxDepth;
    }

    /// <summary>
    /// Reads <paramref name="json"/>, which must be one JSON value and nothing after it. Values of an earlier read
    /// stop working.
    /// </summary>
    /// <returns>False when the text is not JSON, with the first problem in <paramref name="error"/>.</returns>
    public bool TryRead(string json, out NanoJsonValue root, out NanoReadError error)
    {
        SerializationCompat.ThrowIfNull(json, nameof(json));
        SerializationCompat.ThrowIfDisposed(_disposed, this);
        unchecked
        {
            _version++;
        }

        _source = json;
        _count = 0;
        _textLength = 0;

        if (Parse(json, out error))
        {
            root = new NanoJsonValue(this, 0, _version);
            return true;
        }

        _source = string.Empty;
        _count = 0;
        root = default;
        return false;
    }

    /// <summary>Returns the reader's buffers. Every value it gave throws from then on.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        unchecked
        {
            _version++;
        }

        _source = string.Empty;
        _count = 0;
        NanoBuffers.Return(ref _nodes);
        NanoBuffers.Return(ref _text);
        NanoBuffers.Return(ref _scratch);
    }

    internal string Source => _source;

    internal ref readonly Node GetNode(int index, int version)
    {
        Node[]? nodes = _nodes;
        if (version != _version || nodes is null)
        {
            throw Stale();
        }

        return ref nodes[index];
    }

    internal ReadOnlySpan<char> GetText(in Node node) =>
        (node.Flags & FlagDecoded) != 0
            ? _text.AsSpan(node.Payload, node.Length)
            : _source.AsSpan(node.Start + 1, node.End - node.Start - 2);

    /// <summary>
    /// The index of the value of the last property with the name, or -1. The last one, because
    /// <c>System.Text.Json</c> lets a later property replace an earlier one.
    /// </summary>
    internal int FindProperty(int index, int version, ReadOnlySpan<char> name, bool ignoreCase)
    {
        ref readonly Node container = ref GetNode(index, version);
        if (container.Type != (byte)NanoJsonType.Object)
        {
            return -1;
        }

        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int match = -1;
        int key = index + 1;
        int end = container.Next;
        while (key < end)
        {
            int value = key + 1;
            if (GetText(in GetNode(key, version)).Equals(name, comparison))
            {
                match = value;
            }

            key = GetNode(value, version).Next;
        }

        return match;
    }

    private Exception Stale() =>
        _disposed
            ? new ObjectDisposedException(nameof(NanoJsonReader))
            : new InvalidOperationException("The value is from an earlier read of this reader.");

    private bool Parse(string s, out NanoReadError error)
    {
        int length = s.Length;
        int pos = length > 0 && s[0] == '\uFEFF' ? 1 : 0;

        // The innermost container being read, or -1 at the root.
        int open = -1;
        int depth = 0;

        if (!SkipTriviaBeforeToken(s, ref pos, out error))
        {
            return false;
        }

        while (true)
        {
            // A value starts at pos.
            char c = s[pos];
            bool closing = false;
            if (c is '{' or '[')
            {
                if (depth == _maxDepth)
                {
                    return Fail(
                        out error,
                        NanoReadErrorKind.DepthExceeded,
                        $"Maximum depth of {_maxDepth.ToString(CultureInfo.InvariantCulture)} exceeded",
                        pos,
                        null
                    );
                }

                int container = Add(c == '{' ? NanoJsonType.Object : NanoJsonType.Array, pos, pos + 1, 0);
                Nodes[container].Next = open;
                open = container;
                depth++;
                pos++;
                if (!SkipTriviaBeforeToken(s, ref pos, out error))
                {
                    return false;
                }

                if (s[pos] != (c == '{' ? '}' : ']'))
                {
                    if (c == '{' && !ReadKey(s, ref pos, out error))
                    {
                        return false;
                    }

                    continue;
                }

                closing = true;
            }
            else if (!ReadScalar(s, ref pos, out error))
            {
                return false;
            }

            // A value has ended, or pos is at the end of an empty container.
            while (true)
            {
                if (closing)
                {
                    if (!_allowDuplicateKeys && FindDuplicateKey(open) is >= 0 and int duplicate)
                    {
                        Node key = Nodes[duplicate];
                        return Fail(
                            out error,
                            NanoReadErrorKind.DuplicateKey,
                            $"Duplicate key '{GetText(in key).ToString()}'",
                            key.Start,
                            key.End
                        );
                    }

                    ref Node closed = ref Nodes[open];
                    int parent = closed.Next;
                    closed.End = pos + 1;
                    closed.Next = _count;
                    open = parent;
                    depth--;
                    pos++;
                    closing = false;
                }

                if (open < 0)
                {
                    if (!SkipTrivia(s, ref pos, out error))
                    {
                        return false;
                    }

                    return pos >= length || Fail(out error, $"Unexpected trailing character '{s[pos]}'", pos);
                }

                Nodes[open].Payload++;
                if (!SkipTriviaBeforeToken(s, ref pos, out error))
                {
                    return false;
                }

                bool isObject = Nodes[open].Type == (byte)NanoJsonType.Object;
                char closer = isObject ? '}' : ']';
                if (s[pos] == closer)
                {
                    closing = true;
                    continue;
                }

                if (s[pos] != ',')
                {
                    return Fail(
                        out error,
                        NanoReadErrorKind.MissingSeparator,
                        isObject ? "Expected comma or end of object" : "Expected comma or end of array",
                        pos,
                        endIndex: null
                    );
                }

                int comma = pos;
                pos++;
                if (!SkipTriviaBeforeToken(s, ref pos, out error))
                {
                    return false;
                }

                if (s[pos] == closer)
                {
                    if (!_allowTrailingCommas)
                    {
                        return Fail(out error, "Trailing comma is not allowed", comma);
                    }

                    closing = true;
                    continue;
                }

                if (isObject && !ReadKey(s, ref pos, out error))
                {
                    return false;
                }

                break;
            }
        }
    }

    // The second of two properties with the same name in the object that is about to close, or -1.
    private int FindDuplicateKey(int container)
    {
        Node[] nodes = Nodes;
        int count = nodes[container].Type == (byte)NanoJsonType.Object ? nodes[container].Payload : 0;
        if (count < 2)
        {
            return -1;
        }

        NanoBuffers.EnsureCapacity(ref _scratch, 0, count);
        int[] keys = _scratch ?? throw new InvalidOperationException("The scratch buffer was not rented.");
        int found = 0;
        for (int key = container + 1; key < _count; key = nodes[key + 1].Next)
        {
            keys[found++] = key;
        }

        return NanoKeys.FindDuplicate(keys, found, new KeyTexts(this));
    }

    private readonly struct KeyTexts(NanoJsonReader reader) : INanoKeyTexts
    {
        public ReadOnlySpan<char> GetKeyText(int key) => reader.GetText(in reader.Nodes[key]);
    }

    // Reads a property's name and the colon after it, and leaves pos at the property's value.
    private bool ReadKey(string s, ref int pos, out NanoReadError error)
    {
        char c = s[pos];
        if (c != '"')
        {
            return Fail(
                out error,
                c is '{' or '[' or '-' or 't' or 'f' or 'n' or (>= '0' and <= '9')
                    ? "Keys in json object must be string"
                    : $"Unexpected character '{c}'",
                pos
            );
        }

        if (!ReadString(s, ref pos, out error))
        {
            return false;
        }

        // Only whitespace, since System.Text.Json takes no comment between a name and its colon.
        while (pos < s.Length && s[pos] is ' ' or '\t' or '\n' or '\r')
        {
            pos++;
        }

        if (pos >= s.Length)
        {
            return Fail(out error, "End of json encountered", pos);
        }

        if (s[pos] != ':')
        {
            return Fail(
                out error,
                NanoReadErrorKind.MissingColon,
                "Expected colon after property name",
                pos,
                endIndex: null
            );
        }

        pos++;
        return SkipTriviaBeforeToken(s, ref pos, out error);
    }

    private bool ReadScalar(string s, ref int pos, out NanoReadError error)
    {
        char c = s[pos];
        switch (c)
        {
            case '"':
                return ReadString(s, ref pos, out error);
            case 't':
                return ReadLiteral(s, ref pos, "true", NanoJsonType.Boolean, FlagTrue, out error);
            case 'f':
                return ReadLiteral(s, ref pos, "false", NanoJsonType.Boolean, 0, out error);
            case 'n':
                return ReadLiteral(s, ref pos, "null", NanoJsonType.Null, 0, out error);
            default:
                return c is '-' or (>= '0' and <= '9')
                    ? ReadNumber(s, ref pos, out error)
                    : Fail(out error, $"Unexpected character '{c}'", pos);
        }
    }

    private bool ReadLiteral(
        string s,
        ref int pos,
        string literal,
        NanoJsonType type,
        byte flags,
        out NanoReadError error
    )
    {
        if (string.CompareOrdinal(s, pos, literal, 0, literal.Length) != 0)
        {
            return Fail(out error, "Invalid json literal", pos, Math.Min(pos + literal.Length, s.Length));
        }

        Add(type, pos, pos + literal.Length, flags);
        pos += literal.Length;
        error = default;
        return true;
    }

    private bool ReadNumber(string s, ref int pos, out NanoReadError error)
    {
        int length = s.Length;
        int start = pos;
        int i = pos;
        bool integer = true;
        bool valid = true;

        if (s[i] == '-')
        {
            i++;
        }

        if (i < length && s[i] == '0')
        {
            i++;
        }
        else if (i < length && s[i] is >= '1' and <= '9')
        {
            i = SkipDigits(s, i);
        }
        else
        {
            valid = false;
        }

        if (valid && i < length && s[i] == '.')
        {
            integer = false;
            int digits = i + 1;
            i = SkipDigits(s, digits);
            valid = i > digits;
        }

        if (valid && i < length && s[i] is 'e' or 'E')
        {
            integer = false;
            i++;
            if (i < length && s[i] is '+' or '-')
            {
                i++;
            }

            int digits = i;
            i = SkipDigits(s, digits);
            valid = i > digits;
        }

        // What reads as a number must be one as a whole, so 01 is not 0 followed by 1.
        if (!valid || (i < length && IsNumberChar(s[i])))
        {
            int end = i;
            while (end < length && IsNumberChar(s[end]))
            {
                end++;
            }

            return Fail(out error, "Invalid number", start, Math.Max(end, start + 1));
        }

        Add(NanoJsonType.Number, start, i, integer ? FlagInteger : (byte)0);
        pos = i;
        error = default;
        return true;
    }

    private static int SkipDigits(string s, int i)
    {
        while (i < s.Length && s[i] is >= '0' and <= '9')
        {
            i++;
        }

        return i;
    }

    private static bool IsNumberChar(char c) => c is (>= '0' and <= '9') or '-' or '+' or '.' or 'e' or 'E';

    private bool ReadString(string s, ref int pos, out NanoReadError error)
    {
        int length = s.Length;
        int start = pos;
        int i = pos + 1;
        bool escaped = false;
        while (true)
        {
            if (i >= length)
            {
                return Fail(out error, NanoReadErrorKind.UnterminatedString, "Unterminated string", start, length);
            }

            char c = s[i];
            if (c == '"')
            {
                break;
            }

            if (c < 0x20)
            {
                return Fail(out error, "Unescaped control character in string", i);
            }

            if (c != '\\')
            {
                i++;
                continue;
            }

            escaped = true;
            if (i + 1 >= length)
            {
                return Fail(out error, NanoReadErrorKind.UnterminatedString, "Unterminated string", start, length);
            }

            char escape = s[i + 1];
            if (escape is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't')
            {
                i += 2;
            }
            else if (escape == 'u' && i + 6 <= length && IsHex(s, i + 2))
            {
                i += 6;
            }
            else
            {
                return Fail(
                    out error,
                    NanoReadErrorKind.InvalidEscape,
                    "Invalid escape sequence in string",
                    i,
                    Math.Min(i + 2, length)
                );
            }
        }

        int index = Add(NanoJsonType.String, start, i + 1, 0);
        if (escaped)
        {
            Decode(s, start + 1, i, index);
        }

        pos = i + 1;
        error = default;
        return true;
    }

    private static bool IsHex(string s, int start)
    {
        for (int i = start; i < start + 4; i++)
        {
            if (HexValue(s[i]) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static int HexValue(char c) =>
        c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'F' => c - 'A' + 10,
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => -1,
        };

    // Writes the text of a string that has escapes, which ReadString has checked, to the text buffer.
    private void Decode(string s, int start, int end, int index)
    {
        NanoBuffers.EnsureCapacity(ref _text, _textLength, _textLength + (end - start));
        char[] text = _text ?? throw new InvalidOperationException("The text buffer was not rented.");
        int offset = _textLength;
        int written = offset;
        int i = start;
        while (i < end)
        {
            char c = s[i++];
            if (c != '\\')
            {
                text[written++] = c;
                continue;
            }

            char escape = s[i++];
            switch (escape)
            {
                case 'b':
                    text[written++] = '\b';
                    break;
                case 'f':
                    text[written++] = '\f';
                    break;
                case 'n':
                    text[written++] = '\n';
                    break;
                case 'r':
                    text[written++] = '\r';
                    break;
                case 't':
                    text[written++] = '\t';
                    break;
                case 'u':
                    text[written++] = (char)(
                        (HexValue(s[i]) << 12)
                        | (HexValue(s[i + 1]) << 8)
                        | (HexValue(s[i + 2]) << 4)
                        | HexValue(s[i + 3])
                    );
                    i += 4;
                    break;
                default:
                    text[written++] = escape;
                    break;
            }
        }

        _textLength = written;
        ref Node node = ref Nodes[index];
        node.Payload = offset;
        node.Length = written - offset;
        node.Flags |= FlagDecoded;
    }

    // Skips whitespace and comments, and fails when the text ends there, since a token must follow.
    private bool SkipTriviaBeforeToken(string s, ref int pos, out NanoReadError error)
    {
        if (!SkipTrivia(s, ref pos, out error))
        {
            return false;
        }

        return pos < s.Length || Fail(out error, "End of json encountered", pos);
    }

    private bool SkipTrivia(string s, ref int pos, out NanoReadError error)
    {
        int length = s.Length;
        while (pos < length)
        {
            char c = s[pos];
            if (c is ' ' or '\t' or '\n' or '\r')
            {
                pos++;
                continue;
            }

            if (c != '/' || !_allowComments || pos + 1 >= length)
            {
                break;
            }

            if (s[pos + 1] == '/')
            {
                pos += 2;
                while (pos < length && s[pos] is not ('\n' or '\r'))
                {
                    // As System.Text.Json, which takes neither of these line breaks in a comment.
                    if (s[pos] is LineSeparator or ParagraphSeparator)
                    {
                        return Fail(out error, "Unexpected line separator in comment", pos);
                    }

                    pos++;
                }
            }
            else if (s[pos + 1] == '*')
            {
                int close = s.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    return Fail(out error, "Unterminated comment", pos, length);
                }

                pos = close + 2;
            }
            else
            {
                break;
            }
        }

        error = default;
        return true;
    }

    private Node[] Nodes => _nodes ?? throw new InvalidOperationException("The node buffer was not rented.");

    private int Add(NanoJsonType type, int start, int end, byte flags)
    {
        NanoBuffers.EnsureCapacity(ref _nodes, _count, _count + 1);
        int index = _count++;
        Nodes[index] = new Node
        {
            Start = start,
            End = end,
            Next = index + 1,
            Type = (byte)type,
            Flags = flags,
        };
        return index;
    }

    private bool Fail(out NanoReadError error, string message, int index, int? endIndex = null) =>
        Fail(out error, NanoReadErrorKind.Syntax, message, index, endIndex);

    private bool Fail(out NanoReadError error, NanoReadErrorKind kind, string message, int index, int? endIndex)
    {
        error = new NanoReadError(kind, message, _source, index, endIndex);
        return false;
    }
}
