using System;
using System.Globalization;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Reads a stream of YAML documents in one pass, checking all of it, and gives their values as
/// <see cref="NanoYamlValue"/> handles. Text that is not YAML is an expected outcome, so <see cref="TryRead"/>
/// returns the problem instead of throwing. It has the shape of <see cref="NanoJsonReader"/>.
/// </summary>
/// <remarks>
/// <para>
/// It reads the part of YAML 1.2 that configuration files use: block and flow mappings and sequences, plain,
/// quoted and block scalars typed by the core schema, comments, and several documents in one stream. Anchors,
/// aliases and tags are recorded on the values that have them and not applied, so that a caller can refuse them.
/// Explicit keys (<c>? key</c>), directives and tabs as indentation are problems.
/// </para>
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
sealed partial class NanoYamlReader : IDisposable
{
    /// <summary>How deep a document may nest unless the reader is told otherwise.</summary>
    public const int DefaultMaxDepth = 64;

    // What a method that gives a node's index gives when it has recorded a problem instead.
    private const int Failed = -1;

    // The integers a value's anchor and tag take in the properties buffer: where each starts and ends.
    private const int PropertySize = 4;

    internal struct Node
    {
        public int Start;
        public int End;

        // The next item of the sequence, or the next key or value of the mapping, that this is in. -1 at the end.
        public int Next;

        // A mapping's or sequence's first key or item, or -1. A scalar's length in the text buffer.
        public int First;

        // A mapping's or sequence's count. A scalar's offset in the text buffer, or -1 when its text is a slice
        // of the source.
        public int Payload;

        // Where the value's anchor and tag are in the properties buffer, or -1 when it has neither.
        public int Properties;

        public byte Type;
        public byte Style;
    }

    private readonly bool _allowDuplicateKeys;
    private readonly int _maxDepth;

    private string _input = string.Empty;
    private int _length;
    private int _pos;
    private int _lineStart;
    private NanoReadError _error;

    private Node[]? _nodeBuffer;
    private int _nodeCount;
    private char[]? _text;
    private int _textLength;
    private int[]? _properties;
    private int _propertyCount;
    private int[]? _roots;
    private int _rootCount;
    private int[]? _scratch;
    private int _version;
    private bool _disposed;

    /// <param name="allowDuplicateKeys">
    /// Whether a mapping may have a key twice. YAML does not allow it, but many readers do.
    /// </param>
    /// <param name="maxDepth">
    /// How deep mappings and sequences may nest. The reader recurses that deep, so keep it far below what the
    /// stack holds.
    /// </param>
    public NanoYamlReader(bool allowDuplicateKeys = false, int maxDepth = DefaultMaxDepth)
    {
        if (maxDepth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be at least 1.");
        }

        _allowDuplicateKeys = allowDuplicateKeys;
        _maxDepth = maxDepth;
    }

    /// <summary>The number of documents in the stream that was read. 0 when it had only comments or nothing.</summary>
    public int DocumentCount => _rootCount;

    /// <summary>
    /// Reads <paramref name="yaml"/>, a stream of any number of documents. Values of an earlier read stop working.
    /// </summary>
    /// <param name="yaml">The text to read.</param>
    /// <param name="root">
    /// The first document, or a value of type <see cref="NanoYamlType.Undefined"/> when the stream has none. See
    /// <see cref="DocumentCount"/> and <see cref="GetDocument"/> for a stream that may have several.
    /// </param>
    /// <param name="error">The first problem, when the text is not YAML.</param>
    /// <returns>False when the text is not YAML.</returns>
    public bool TryRead(string yaml, out NanoYamlValue root, out NanoReadError error)
    {
        SerializationCompat.ThrowIfNull(yaml, nameof(yaml));
        SerializationCompat.ThrowIfDisposed(_disposed, this);
        unchecked
        {
            _version++;
        }

        _input = yaml;
        _length = yaml.Length;
        _pos = _length > 0 && yaml[0] == '\uFEFF' ? 1 : 0;
        _lineStart = _pos;
        _error = default;
        _nodeCount = 0;
        _textLength = 0;
        _propertyCount = 0;
        _rootCount = 0;

        if (ReadStream() && _error.Kind == NanoReadErrorKind.None)
        {
            error = default;
            root = _rootCount > 0 ? GetDocument(0) : default;
            return true;
        }

        error = _error;
        _input = string.Empty;
        _length = 0;
        _nodeCount = 0;
        _rootCount = 0;
        root = default;
        return false;
    }

    /// <summary>A document of the stream that was read.</summary>
    public NanoYamlValue GetDocument(int index)
    {
        int[]? roots = _roots;
        if (index < 0 || index >= _rootCount || roots is null)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return new NanoYamlValue(this, roots[index], _version);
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

        _input = string.Empty;
        _length = 0;
        _nodeCount = 0;
        _rootCount = 0;
        NanoBuffers.Return(ref _nodeBuffer);
        NanoBuffers.Return(ref _text);
        NanoBuffers.Return(ref _properties);
        NanoBuffers.Return(ref _roots);
        NanoBuffers.Return(ref _scratch);
    }

    internal string Source => _input;

    internal ref readonly Node GetNode(int index, int version)
    {
        Node[]? nodes = _nodeBuffer;
        if (version != _version || nodes is null)
        {
            throw _disposed
                ? new ObjectDisposedException(nameof(NanoYamlReader))
                : new InvalidOperationException("The value is from an earlier read of this reader.");
        }

        return ref nodes[index];
    }

    /// <summary>The text of a scalar, or the name of an alias.</summary>
    internal ReadOnlySpan<char> GetText(in Node node)
    {
        if (node.Type == (byte)NanoYamlType.Alias)
        {
            return _input.AsSpan(node.Start + 1, node.End - node.Start - 1);
        }

        if (node.Payload >= 0)
        {
            return _text.AsSpan(node.Payload, node.First);
        }

        return (NanoYamlScalarStyle)node.Style is NanoYamlScalarStyle.SingleQuoted or NanoYamlScalarStyle.DoubleQuoted
            ? _input.AsSpan(node.Start + 1, node.End - node.Start - 2)
            : _input.AsSpan(node.Start, node.End - node.Start);
    }

    internal ReadOnlySpan<char> GetAnchor(in Node node) => Property(in node, 0);

    internal ReadOnlySpan<char> GetTag(in Node node) => Property(in node, 2);

    // An anchor is kept without its &, and a tag with its !.
    internal int GetAnchorStart(in Node node) => PropertyStart(in node, 0) is >= 0 and var start ? start - 1 : -1;

    internal int GetTagStart(in Node node) => PropertyStart(in node, 2);

    /// <summary>The index of the value of the last entry whose key is a scalar with the name, or -1.</summary>
    internal int FindProperty(int index, int version, ReadOnlySpan<char> name, bool ignoreCase)
    {
        ref readonly Node container = ref GetNode(index, version);
        if (container.Type != (byte)NanoYamlType.Mapping)
        {
            return -1;
        }

        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int match = -1;
        int key = container.First;
        while (key >= 0)
        {
            ref readonly Node keyNode = ref GetNode(key, version);
            int value = keyNode.Next;
            if (IsScalar(keyNode.Type) && GetText(in keyNode).Equals(name, comparison))
            {
                match = value;
            }

            key = GetNode(value, version).Next;
        }

        return match;
    }

    private ReadOnlySpan<char> Property(in Node node, int offset)
    {
        int[]? properties = _properties;
        if (node.Properties < 0 || properties is null)
        {
            return default;
        }

        int start = properties[node.Properties + offset];
        return start < 0 ? default : _input.AsSpan(start, properties[node.Properties + offset + 1] - start);
    }

    private int PropertyStart(in Node node, int offset) =>
        node.Properties >= 0 && _properties is { } properties ? properties[node.Properties + offset] : -1;

    private static bool IsScalar(byte type) =>
        (NanoYamlType)type
            is NanoYamlType.Null
                or NanoYamlType.Boolean
                or NanoYamlType.Integer
                or NanoYamlType.Float
                or NanoYamlType.String;

    private Node[] Nodes => _nodeBuffer ?? throw new InvalidOperationException("The node buffer was not rented.");

    private bool ReadStream()
    {
        while (true)
        {
            int indent = SkipBlankLinesAndComments();
            if (indent < 0)
            {
                return false;
            }

            if (IsEof)
            {
                return true;
            }

            if (indent == 0 && _input[_pos] == '%')
            {
                return Fail(NanoReadErrorKind.Unsupported, "YAML directives are not supported.", _pos);
            }

            if (indent == 0 && IsDocumentEndMarker())
            {
                _pos += 3;
                if (!ExpectRestOfLineEmpty())
                {
                    return false;
                }

                continue;
            }

            int root;
            if (indent == 0 && IsDocumentStartMarker())
            {
                int documentStart = _pos;
                _pos += 3;
                SkipSpacesAndTabs();
                if (!AtEndOfLine)
                {
                    root = ReadBlockValueOnSameLine(
                        parentIndent: -1,
                        depth: 0,
                        isMappingValue: false,
                        properties: -1,
                        afterDocumentMarker: true
                    );
                }
                else
                {
                    SkipCommentAndLineBreak();
                    int nextIndent = SkipBlankLinesAndComments();
                    if (nextIndent < 0)
                    {
                        return false;
                    }

                    if (AtEndOfDocument(nextIndent))
                    {
                        AddRoot(AddEmptyScalar(documentStart + 3, -1));
                        continue;
                    }

                    root = ReadBlockNode(nextIndent, parentIndent: -1, depth: 0, properties: -1);
                }
            }
            else
            {
                root = ReadBlockNode(indent, parentIndent: -1, depth: 0, properties: -1);
            }

            if (root < 0)
            {
                return false;
            }

            AddRoot(root);

            // Only another document, or the end, may follow one.
            int after = SkipBlankLinesAndComments();
            if (after < 0)
            {
                return false;
            }

            if (!AtEndOfDocument(after))
            {
                return Fail("Unexpected content after document.", _pos);
            }
        }
    }

    private void AddRoot(int index)
    {
        NanoBuffers.EnsureCapacity(ref _roots, _rootCount, _rootCount + 1);
        (_roots ?? throw new InvalidOperationException("The roots buffer was not rented."))[_rootCount++] = index;
    }

    // Problems

    // Records the first problem. A method that reads a node gives this as the node.
    private int NoNode(string message, int index) => NoNode(NanoReadErrorKind.Syntax, message, index);

    private int NoNode(NanoReadErrorKind kind, string message, int index)
    {
        Fail(kind, message, index);
        return Failed;
    }

    private bool Fail(string message, int index) => Fail(NanoReadErrorKind.Syntax, message, index);

    private bool Fail(NanoReadErrorKind kind, string message, int index)
    {
        if (_error.Kind == NanoReadErrorKind.None)
        {
            _error = new NanoReadError(kind, message, _input, index, null);
        }

        return false;
    }

    private bool Enter(int depth, int index, out int nextDepth)
    {
        nextDepth = depth + 1;
        return nextDepth <= _maxDepth
            || Fail(
                NanoReadErrorKind.DepthExceeded,
                $"Nesting depth exceeds maximum of {_maxDepth.ToString(CultureInfo.InvariantCulture)}.",
                index
            );
    }

    // Nodes

    private int AddNode(NanoYamlType type, NanoYamlScalarStyle style, int start, int end, int properties)
    {
        NanoBuffers.EnsureCapacity(ref _nodeBuffer, _nodeCount, _nodeCount + 1);
        int index = _nodeCount++;
        Nodes[index] = new Node
        {
            Type = (byte)type,
            Style = (byte)style,
            Start = start,
            End = end,
            Next = -1,
            First = -1,
            Payload = -1,
            Properties = properties,
        };
        return index;
    }

    private int AddContainer(NanoYamlType type, int start, int properties)
    {
        int index = AddNode(type, NanoYamlScalarStyle.Plain, start, start, properties);
        Nodes[index].Payload = 0;
        return index;
    }

    // A scalar whose text is in the text buffer from textStart to the buffer's end, or a slice of the source when
    // textStart is -1.
    private int AddScalar(NanoYamlScalarStyle style, int start, int end, int textStart, int properties)
    {
        ReadOnlySpan<char> text =
            textStart >= 0 ? _text.AsSpan(textStart, _textLength - textStart) : _input.AsSpan(start, end - start);

        // Only a plain scalar is anything but a string.
        NanoYamlType type = style == NanoYamlScalarStyle.Plain ? NanoYamlCoreSchema.Resolve(text) : NanoYamlType.String;
        int index = AddNode(type, style, start, end, properties);
        if (textStart >= 0)
        {
            ref Node node = ref Nodes[index];
            node.Payload = textStart;
            node.First = _textLength - textStart;
        }

        return index;
    }

    // A scalar with no text, where the document gives a value none, such as after "key:". It has no source either,
    // so it is where the value would have been.
    private int AddEmptyScalar(int position, int properties) =>
        AddScalar(NanoYamlScalarStyle.Plain, position, position, textStart: -1, properties);

    private void Link(int container, ref int last, int child)
    {
        Node[] nodes = Nodes;
        if (last < 0)
        {
            nodes[container].First = child;
        }
        else
        {
            nodes[last].Next = child;
        }

        last = child;
    }

    // Text

    private void Append(char c)
    {
        NanoBuffers.EnsureCapacity(ref _text, _textLength, _textLength + 1);
        TextBuffer[_textLength++] = c;
    }

    private void Append(char c, int count)
    {
        NanoBuffers.EnsureCapacity(ref _text, _textLength, _textLength + count);
        TextBuffer.AsSpan(_textLength, count).Fill(c);
        _textLength += count;
    }

    private void Append(int start, int length)
    {
        NanoBuffers.EnsureCapacity(ref _text, _textLength, _textLength + length);
        _input.CopyTo(start, TextBuffer, _textLength, length);
        _textLength += length;
    }

    private char[] TextBuffer => _text ?? throw new InvalidOperationException("The text buffer was not rented.");

    // Removes the spaces and tabs at the end of the text buffer, down to the floor.
    private void TrimTrailingSpaces(int floor)
    {
        char[]? text = _text;
        while (text is not null && _textLength > floor && text[_textLength - 1] is ' ' or '\t')
        {
            _textLength--;
        }
    }

    // Duplicate keys

    // Fails when the mapping, which has just been read, has a key twice.
    private bool CheckDuplicateKeys(int mapping)
    {
        if (_allowDuplicateKeys)
        {
            return true;
        }

        int duplicate = FindDuplicateKey(mapping);
        if (duplicate < 0)
        {
            return true;
        }

        Node key = Nodes[duplicate];
        return Fail(NanoReadErrorKind.DuplicateKey, $"Duplicate key '{GetText(in key).ToString()}'.", key.Start);
    }

    // The second of two scalar keys with the same text, or -1. A key that is a mapping, a sequence or an alias is
    // not compared.
    private int FindDuplicateKey(int mapping)
    {
        Node[] nodes = Nodes;
        int count = nodes[mapping].Payload;
        if (count < 2)
        {
            return -1;
        }

        NanoBuffers.EnsureCapacity(ref _scratch, 0, count);
        int[] keys = _scratch ?? throw new InvalidOperationException("The scratch buffer was not rented.");
        int found = 0;
        for (int key = nodes[mapping].First; key >= 0; key = nodes[nodes[key].Next].Next)
        {
            if (IsScalar(nodes[key].Type))
            {
                keys[found++] = key;
            }
        }

        return NanoKeys.FindDuplicate(keys, found, new KeyTexts(this));
    }

    private readonly struct KeyTexts(NanoYamlReader reader) : INanoKeyTexts
    {
        public ReadOnlySpan<char> GetKeyText(int key) => reader.GetText(in reader.Nodes[key]);
    }

    // Scanning

    private bool IsEof => _pos >= _length;

    private int CurrentIndent => _pos - _lineStart;

    // Nothing but a comment is left on the line.
    private bool AtEndOfLine => IsEof || IsLineBreak(_input[_pos]) || _input[_pos] == '#';

    // The colon that makes what came before it a mapping's key.
    private bool AtMappingColon => !IsEof && _input[_pos] == ':' && IsSpaceOrLineBreakOrEof(_pos + 1);

    // The stream has ended, or a marker at the start of the line ends the document.
    private bool AtEndOfDocument(int indent) =>
        IsEof || (indent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker()));

    private bool IsBlockSequenceIndicator() => !IsEof && _input[_pos] == '-' && IsSpaceOrLineBreakOrEof(_pos + 1);

    private bool IsExplicitKeyIndicator() => !IsEof && _input[_pos] == '?' && IsSpaceOrLineBreakOrEof(_pos + 1);

    private bool IsDocumentStartMarker() => IsMarker('-');

    private bool IsDocumentEndMarker() => IsMarker('.');

    private bool IsMarker(char c) =>
        _pos + 3 <= _length
        && _input[_pos] == c
        && _input[_pos + 1] == c
        && _input[_pos + 2] == c
        && IsSpaceOrLineBreakOrEof(_pos + 3);

    private bool IsSpaceOrLineBreakOrEof(int index) => index >= _length || IsSpaceOrLineBreak(_input[index]);

    private bool IsFlowSeparatorOrEolOrEof(int index) =>
        index >= _length || IsSpaceOrLineBreak(_input[index]) || _input[index] is ',' or ']' or '}';

    private static bool IsSpaceOrLineBreak(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool IsLineBreak(char c) => c is '\r' or '\n';

    private static bool IsAnchorChar(char c) => !IsSpaceOrLineBreak(c) && c is not (',' or '[' or ']' or '{' or '}');

    private void AdvanceLineBreak()
    {
        if (_input[_pos] == '\r' && _pos + 1 < _length && _input[_pos + 1] == '\n')
        {
            _pos++;
        }

        _pos++;
        _lineStart = _pos;
    }

    private void SkipSpacesAndTabs()
    {
        while (!IsEof && _input[_pos] is ' ' or '\t')
        {
            _pos++;
        }
    }

    private void SkipCommentAndLineBreak()
    {
        SkipSpacesAndTabs();
        if (!IsEof && _input[_pos] == '#')
        {
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                _pos++;
            }
        }

        if (!IsEof && IsLineBreak(_input[_pos]))
        {
            AdvanceLineBreak();
        }
    }

    private bool ExpectRestOfLineEmpty()
    {
        SkipSpacesAndTabs();
        if (!AtEndOfLine)
        {
            return Fail($"Unexpected trailing content '{_input[_pos]}'.", _pos);
        }

        SkipCommentAndLineBreak();
        return true;
    }

    // Moves to the next line that has content and gives its indentation, 0 at the end of the stream, or Failed
    // when a tab indents the line.
    private int SkipBlankLinesAndComments()
    {
        while (!IsEof)
        {
            while (!IsEof && _input[_pos] == ' ')
            {
                _pos++;
            }

            int tab = -1;
            if (!IsEof && _input[_pos] == '\t')
            {
                tab = _pos;
                SkipSpacesAndTabs();
            }

            if (IsEof)
            {
                return 0;
            }

            if (IsLineBreak(_input[_pos]))
            {
                AdvanceLineBreak();
            }
            else if (_input[_pos] == '#')
            {
                SkipCommentAndLineBreak();
            }
            else if (tab >= 0)
            {
                return NoNode(NanoReadErrorKind.TabIndentation, "Tabs cannot be used for indentation.", tab);
            }
            else
            {
                return CurrentIndent;
            }
        }

        return 0;
    }

    private void SkipFlowTrivia()
    {
        while (!IsEof)
        {
            char c = _input[_pos];
            if (c is ' ' or '\t')
            {
                _pos++;
            }
            else if (IsLineBreak(c))
            {
                AdvanceLineBreak();
            }
            else if (c == '#')
            {
                while (!IsEof && !IsLineBreak(_input[_pos]))
                {
                    _pos++;
                }
            }
            else
            {
                break;
            }
        }
    }

    // Skips the line break at pos and the empty lines after it, and gives how many of those there were.
    private int ConsumeFoldedLineBreaks()
    {
        AdvanceLineBreak();
        int emptyLines = 0;
        while (!IsEof)
        {
            SkipSpacesAndTabs();
            if (IsEof || !IsLineBreak(_input[_pos]))
            {
                break;
            }

            AdvanceLineBreak();
            emptyLines++;
        }

        return emptyLines;
    }
}
