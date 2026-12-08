using System;
using System.Collections.Generic;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// A zero-dependency parser for a strict YAML 1.2 subset (block/flow mappings and sequences,
/// plain/quoted/block scalars, comments, and multi-document streams). Anchors, aliases, and tags
/// are preserved as node metadata without expanding aliases.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class NanoYamlParser
{
    private readonly string _input;
    private readonly int _length;
    private readonly YamlReadOptions _options;

    private int _pos;
    private int _line = 1;
    private int _col = 1;

    private NanoYamlParser(string input, YamlReadOptions options)
    {
        _input = input;
        _length = input.Length;
        _options = options;

        if (_length > 0 && _input[0] == '\uFEFF')
        {
            _pos = 1;
        }
    }

    public static IReadOnlyList<YamlNode> ParseDocuments(string yaml, YamlReadOptions? options = null)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(yaml);
#else
        if (yaml is null)
        {
            throw new ArgumentNullException(nameof(yaml));
        }
#endif

        var parser = new NanoYamlParser(yaml, options ?? YamlReadOptions.Default);
        return parser.ReadAllDocuments();
    }

    public static YamlNode? ParseSingleDocument(string yaml, YamlReadOptions? options = null)
    {
        IReadOnlyList<YamlNode> documents = ParseDocuments(yaml, options);
        if (documents.Count == 0)
        {
            return null;
        }

        if (documents.Count > 1)
        {
            throw new NanoYamlException("Expected a single YAML document.", documents[1].Start);
        }

        return documents[0];
    }

    private List<YamlNode> ReadAllDocuments()
    {
        var documents = new List<YamlNode>();

        while (true)
        {
            int indent = SkipBlankLinesAndComments();
            if (IsEof)
            {
                break;
            }

            if (indent == 0 && _input[_pos] == '%')
            {
                throw new NanoYamlException("YAML directives are not supported.", Mark());
            }

            if (indent == 0 && IsDocumentEndMarker())
            {
                Advance(3);
                ExpectRestOfLineEmpty();
                continue;
            }

            if (indent == 0 && IsDocumentStartMarker())
            {
                YamlMark docStart = Mark();
                Advance(3);
                SkipHorizontalSpacesAndTabs();
                if (!IsEof && !IsLineBreak(_input[_pos]) && _input[_pos] != '#')
                {
                    YamlNode inlineDoc = ParseBlockValueOnSameLine(parentIndent: -1, depth: 0, isMappingValue: false);
                    documents.Add(inlineDoc);
                    EnsureDocumentEnded();
                    continue;
                }

                SkipCommentAndLineBreak();
                int nextIndent = SkipBlankLinesAndComments();
                if (IsEof || (nextIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker())))
                {
                    documents.Add(new YamlScalar(string.Empty, YamlScalarStyle.Plain, docStart, Mark()));
                    continue;
                }

                YamlNode doc = ParseBlockNode(nextIndent, depth: 0, anchor: null, tag: null);
                documents.Add(doc);
                EnsureDocumentEnded();
                continue;
            }

            YamlNode root = ParseBlockNode(indent, depth: 0, anchor: null, tag: null);
            documents.Add(root);
            EnsureDocumentEnded();
        }

        return documents;
    }

    private void EnsureDocumentEnded()
    {
        int indent = SkipBlankLinesAndComments();
        if (IsEof)
        {
            return;
        }

        if (indent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker()))
        {
            return;
        }

        throw new NanoYamlException("Unexpected content after document.", Mark());
    }

    private YamlNode ParseBlockNode(int indent, int depth, string? anchor, string? tag)
    {
        YamlMark start = Mark();

        if (IsBlockSequenceIndicator())
        {
            return ParseBlockSequence(indent, depth, anchor, tag, start);
        }

        if (IsExplicitKeyIndicator())
        {
            throw new NanoYamlException("Explicit mapping keys are not supported.", Mark());
        }

        char c = _input[_pos];
        if (c == '[')
        {
            YamlNode seq = ParseFlowSequence(depth, anchor, tag);
            ExpectRestOfLineEmpty();
            return seq;
        }

        if (c == '{')
        {
            YamlNode map = ParseFlowMapping(depth, anchor, tag);
            ExpectRestOfLineEmpty();
            return map;
        }

        if (c == '*')
        {
            if (anchor is not null || tag is not null)
            {
                throw new NanoYamlException("Aliases cannot have anchors or tags.", Mark());
            }

            YamlNode alias = ParseAlias();
            ExpectRestOfLineEmpty();
            return alias;
        }

        if (c is '|' or '>')
        {
            return ParseBlockScalar(parentIndent: indent - 1, anchor, tag);
        }

        if (IsBlockMappingLine())
        {
            return ParseBlockMapping(indent, depth, anchor, tag, start);
        }

        // Node properties (&anchor / !tag) may precede a nested block node or scalar.
        if (c is '&' or '!')
        {
            (string? propAnchor, string? propTag) = ParseNodeProperties(anchor, tag);
            SkipHorizontalSpacesAndTabs();
            if (IsEof || IsLineBreak(_input[_pos]) || _input[_pos] == '#')
            {
                SkipCommentAndLineBreak();
                int nextIndent = SkipBlankLinesAndComments();
                if (IsEof || (nextIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker())))
                {
                    return new YamlScalar(string.Empty, YamlScalarStyle.Plain, start, Mark(), propAnchor, propTag);
                }

                if (nextIndent >= indent)
                {
                    return ParseBlockNode(nextIndent, depth, propAnchor, propTag);
                }

                return new YamlScalar(string.Empty, YamlScalarStyle.Plain, start, Mark(), propAnchor, propTag);
            }

            return ParseBlockNode(indent, depth, propAnchor, propTag);
        }

        if (c == '\'')
        {
            YamlScalar scalar = ParseSingleQuotedScalar(anchor, tag);
            ExpectRestOfLineEmpty();
            return scalar;
        }

        if (c == '"')
        {
            YamlScalar scalar = ParseDoubleQuotedScalar(anchor, tag);
            ExpectRestOfLineEmpty();
            return scalar;
        }

        return ParsePlainScalarBlock(parentIndent: indent - 1, anchor, tag);
    }

    private YamlMapping ParseBlockMapping(int indent, int depth, string? anchor, string? tag, YamlMark start)
    {
        int nextDepth = EnterContainer(depth, start);
        var entries = new List<YamlMappingEntry>();
        HashSet<string>? seenKeys = _options.AllowDuplicateKeys ? null : new HashSet<string>(StringComparer.Ordinal);
        YamlMark end = start;

        while (true)
        {
            int currentIndent = SkipBlankLinesAndComments();
            if (IsEof || (currentIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker())))
            {
                break;
            }

            if (currentIndent < indent)
            {
                break;
            }

            if (currentIndent > indent)
            {
                throw new NanoYamlException("Unexpected indentation in mapping.", Mark());
            }

            if (IsBlockSequenceIndicator())
            {
                break;
            }

            if (IsExplicitKeyIndicator())
            {
                throw new NanoYamlException("Explicit mapping keys are not supported.", Mark());
            }

            YamlNode key = ParseBlockMappingKey();
            SkipHorizontalSpacesAndTabs();
            if (IsEof || _input[_pos] != ':' || !IsWhitespaceOrLineBreakOrEof(_pos + 1))
            {
                throw new NanoYamlException("Expected ':' after mapping key.", Mark());
            }

            if (seenKeys is not null && key is YamlScalar keyScalar && !seenKeys.Add(keyScalar.Value))
            {
                throw new NanoYamlException($"Duplicate key '{keyScalar.Value}'.", key.Start);
            }

            Advance(); // consume ':'
            SkipHorizontalSpacesAndTabs();

            YamlNode value = ParseBlockValueAfterIndicator(indent, nextDepth, allowSameIndentSequence: true);
            entries.Add(new YamlMappingEntry(key, value));
            end = value.End;
        }

        return new YamlMapping(entries, start, end, anchor, tag);
    }

    private YamlSequence ParseBlockSequence(int indent, int depth, string? anchor, string? tag, YamlMark start)
    {
        int nextDepth = EnterContainer(depth, start);
        var items = new List<YamlNode>();
        YamlMark end = start;

        while (true)
        {
            int currentIndent = SkipBlankLinesAndComments();
            if (IsEof || (currentIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker())))
            {
                break;
            }

            if (currentIndent < indent)
            {
                break;
            }

            if (currentIndent > indent)
            {
                throw new NanoYamlException("Unexpected indentation in sequence.", Mark());
            }

            if (!IsBlockSequenceIndicator())
            {
                break;
            }

            Advance(); // consume '-'
            SkipHorizontalSpacesAndTabs();

            YamlNode item = ParseBlockValueAfterIndicator(indent, nextDepth, allowSameIndentSequence: false);
            items.Add(item);
            end = item.End;
        }

        return new YamlSequence(items, start, end, anchor, tag);
    }

    private YamlNode ParseBlockValueAfterIndicator(int parentIndent, int depth, bool allowSameIndentSequence)
    {
        YamlMark valueStart = Mark();
        string? valAnchor = null;
        string? valTag = null;

        if (!IsEof && _input[_pos] is '&' or '!')
        {
            (valAnchor, valTag) = ParseNodeProperties(null, null);
            SkipHorizontalSpacesAndTabs();
        }

        if (IsEof || IsLineBreak(_input[_pos]) || _input[_pos] == '#')
        {
            YamlMark emptyEnd = Mark();
            SkipCommentAndLineBreak();
            int nextIndent = SkipBlankLinesAndComments();
            if (IsEof || (nextIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker())))
            {
                return new YamlScalar(string.Empty, YamlScalarStyle.Plain, valueStart, emptyEnd, valAnchor, valTag);
            }

            if (nextIndent > parentIndent)
            {
                return ParseBlockNode(nextIndent, depth, valAnchor, valTag);
            }

            if (allowSameIndentSequence && nextIndent == parentIndent && IsBlockSequenceIndicator())
            {
                return ParseBlockSequence(nextIndent, depth, valAnchor, valTag, Mark());
            }

            return new YamlScalar(string.Empty, YamlScalarStyle.Plain, valueStart, emptyEnd, valAnchor, valTag);
        }

        return ParseBlockValueOnSameLine(
            parentIndent,
            depth,
            isMappingValue: allowSameIndentSequence,
            valAnchor,
            valTag
        );
    }

    // After "- " a compact mapping or sequence may follow on the same line, but after "key: " YAML allows neither, so
    // "a: b: c" and "a: - b" are errors rather than a nested mapping and sequence.
    private YamlNode ParseBlockValueOnSameLine(
        int parentIndent,
        int depth,
        bool isMappingValue,
        string? anchor = null,
        string? tag = null
    )
    {
        if (_input[_pos] is '&' or '!')
        {
            (anchor, tag) = ParseNodeProperties(anchor, tag);
            SkipHorizontalSpacesAndTabs();
            if (IsEof || IsLineBreak(_input[_pos]) || _input[_pos] == '#')
            {
                return ParseBlockValueAfterIndicator(parentIndent, depth, allowSameIndentSequence: isMappingValue);
            }
        }

        char c = _input[_pos];
        if (c == '[')
        {
            YamlNode seq = ParseFlowSequence(depth, anchor, tag);
            ExpectRestOfLineEmpty();
            return seq;
        }

        if (c == '{')
        {
            YamlNode map = ParseFlowMapping(depth, anchor, tag);
            ExpectRestOfLineEmpty();
            return map;
        }

        if (c == '*')
        {
            if (anchor is not null || tag is not null)
            {
                throw new NanoYamlException("Aliases cannot have anchors or tags.", Mark());
            }

            YamlNode alias = ParseAlias();
            ExpectRestOfLineEmpty();
            return alias;
        }

        if (c is '|' or '>')
        {
            return ParseBlockScalar(parentIndent, anchor, tag);
        }

        int itemIndent = _col - 1;
        if (IsBlockSequenceIndicator())
        {
            if (isMappingValue)
            {
                throw new NanoYamlException("A block sequence cannot start on the same line as its key.", Mark());
            }

            return ParseBlockSequence(itemIndent, depth, anchor, tag, Mark());
        }

        if (IsBlockMappingLine())
        {
            if (isMappingValue)
            {
                throw new NanoYamlException("A mapping cannot start on the same line as its key.", Mark());
            }

            return ParseBlockMapping(itemIndent, depth, anchor, tag, Mark());
        }

        if (c == '\'')
        {
            YamlScalar scalar = ParseSingleQuotedScalar(anchor, tag);
            ExpectRestOfLineEmpty();
            return scalar;
        }

        if (c == '"')
        {
            YamlScalar scalar = ParseDoubleQuotedScalar(anchor, tag);
            ExpectRestOfLineEmpty();
            return scalar;
        }

        return ParsePlainScalarBlock(parentIndent, anchor, tag);
    }

    private YamlNode ParseBlockMappingKey()
    {
        string? anchor = null;
        string? tag = null;
        if (!IsEof && _input[_pos] is '&' or '!')
        {
            (anchor, tag) = ParseNodeProperties(null, null);
            SkipHorizontalSpacesAndTabs();
        }

        if (IsEof)
        {
            throw new NanoYamlException("Unexpected end of input while reading mapping key.", Mark());
        }

        return _input[_pos] switch
        {
            '\'' => ParseSingleQuotedScalar(anchor, tag),
            '"' => ParseDoubleQuotedScalar(anchor, tag),
            '*' => anchor is null && tag is null
                ? ParseAlias()
                : throw new NanoYamlException("Aliases cannot have anchors or tags.", Mark()),
            _ => ParsePlainMappingKey(anchor, tag),
        };
    }

    private YamlScalar ParsePlainMappingKey(string? anchor, string? tag)
    {
        ThrowIfReservedIndicator();
        YamlMark start = Mark();
        int textStart = _pos;
        int lastNonSpace = _pos;
        YamlMark end = start;

        while (!IsEof && !IsLineBreak(_input[_pos]))
        {
            char c = _input[_pos];
            if (c == ':' && IsWhitespaceOrLineBreakOrEof(_pos + 1))
            {
                break;
            }

            if (c == '#' && _pos > textStart && (_input[_pos - 1] == ' ' || _input[_pos - 1] == '\t'))
            {
                break;
            }

            Advance();
            if (c is not (' ' or '\t'))
            {
                lastNonSpace = _pos;
                end = Mark();
            }
        }

        string value = _input.Substring(textStart, lastNonSpace - textStart);
        return new YamlScalar(value, YamlScalarStyle.Plain, start, end, anchor, tag);
    }

    private YamlScalar ParsePlainScalarBlock(int parentIndent, string? anchor, string? tag)
    {
        ThrowIfReservedIndicator();
        YamlMark start = Mark();
        var sb = new StringBuilder();
        YamlMark end = ReadPlainLineSegment(sb, inFlow: false);

        while (true)
        {
            int savedPos = _pos;
            int savedLine = _line;
            int savedCol = _col;

            SkipCommentAndLineBreak();

            int emptyLines = 0;
            int nextIndent = -1;
            while (!IsEof)
            {
                int spaces = 0;
                while (!IsEof && _input[_pos] == ' ')
                {
                    Advance();
                    spaces++;
                }

                if (!IsEof && _input[_pos] == '\t')
                {
                    // Only a tab error if this line actually continues with content.
                    int check = _pos;
                    while (check < _length && _input[check] is ' ' or '\t')
                    {
                        check++;
                    }

                    if (check < _length && !IsLineBreak(_input[check]) && _input[check] != '#')
                    {
                        throw new NanoYamlException("Tabs cannot be used for indentation.", Mark());
                    }

                    while (!IsEof && _input[_pos] is ' ' or '\t')
                    {
                        Advance();
                    }
                }

                if (IsEof)
                {
                    break;
                }

                if (IsLineBreak(_input[_pos]))
                {
                    AdvanceLineBreak();
                    emptyLines++;
                    continue;
                }

                if (_input[_pos] == '#')
                {
                    // A comment ends a multi-line plain scalar.
                    nextIndent = -1;
                    break;
                }

                nextIndent = spaces;
                break;
            }

            if (
                nextIndent <= parentIndent
                || (nextIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker()))
                || IsBlockSequenceIndicator()
                || IsBlockMappingLine()
            )
            {
                _pos = savedPos;
                _line = savedLine;
                _col = savedCol;
                SkipCommentAndLineBreak();
                break;
            }

            if (emptyLines == 0)
            {
                sb.Append(' ');
            }
            else
            {
                sb.Append('\n', emptyLines);
            }

            end = ReadPlainLineSegment(sb, inFlow: false);
        }

        return new YamlScalar(sb.ToString(), YamlScalarStyle.Plain, start, end, anchor, tag);
    }

    private YamlMark ReadPlainLineSegment(StringBuilder sb, bool inFlow)
    {
        int lineStart = _pos;
        int lastNonSpace = _pos;
        YamlMark end = Mark();

        while (!IsEof && !IsLineBreak(_input[_pos]))
        {
            char c = _input[_pos];
            if (c == '#' && _pos > lineStart && (_input[_pos - 1] == ' ' || _input[_pos - 1] == '\t'))
            {
                break;
            }

            if (inFlow && c is ',' or ']' or '}')
            {
                break;
            }

            if (inFlow && c == ':' && IsFlowSeparatorOrEolOrEof(_pos + 1))
            {
                break;
            }

            if (!inFlow && c == ':' && IsWhitespaceOrLineBreakOrEof(_pos + 1))
            {
                throw new NanoYamlException("Unexpected ':' in plain scalar.", Mark());
            }

            Advance();
            if (c is not (' ' or '\t'))
            {
                lastNonSpace = _pos;
                end = Mark();
            }
        }

        sb.Append(_input, lineStart, lastNonSpace - lineStart);
        return end;
    }

    private YamlSequence ParseFlowSequence(int depth, string? anchor, string? tag)
    {
        YamlMark start = Mark();
        int nextDepth = EnterContainer(depth, start);
        Advance(); // consume '['

        var items = new List<YamlNode>();
        SkipFlowTrivia();

        if (!IsEof && _input[_pos] == ']')
        {
            Advance();
            return new YamlSequence(items, start, Mark(), anchor, tag);
        }

        while (true)
        {
            if (IsEof)
            {
                throw new NanoYamlException("Unterminated flow sequence.", start);
            }

            YamlNode item = ParseFlowNode(nextDepth);
            items.Add(item);
            SkipFlowTrivia();

            if (IsEof)
            {
                throw new NanoYamlException("Unterminated flow sequence.", start);
            }

            if (_input[_pos] == ',')
            {
                Advance();
                SkipFlowTrivia();
                if (!IsEof && _input[_pos] == ']')
                {
                    Advance();
                    return new YamlSequence(items, start, Mark(), anchor, tag);
                }

                continue;
            }

            if (_input[_pos] == ']')
            {
                Advance();
                return new YamlSequence(items, start, Mark(), anchor, tag);
            }

            throw new NanoYamlException("Expected ',' or ']' in flow sequence.", Mark());
        }
    }

    private YamlMapping ParseFlowMapping(int depth, string? anchor, string? tag)
    {
        YamlMark start = Mark();
        int nextDepth = EnterContainer(depth, start);
        Advance(); // consume '{'

        var entries = new List<YamlMappingEntry>();
        HashSet<string>? seenKeys = _options.AllowDuplicateKeys ? null : new HashSet<string>(StringComparer.Ordinal);
        SkipFlowTrivia();

        if (!IsEof && _input[_pos] == '}')
        {
            Advance();
            return new YamlMapping(entries, start, Mark(), anchor, tag);
        }

        while (true)
        {
            if (IsEof)
            {
                throw new NanoYamlException("Unterminated flow mapping.", start);
            }

            YamlNode key = ParseFlowNode(nextDepth);
            if (seenKeys is not null && key is YamlScalar keyScalar && !seenKeys.Add(keyScalar.Value))
            {
                throw new NanoYamlException($"Duplicate key '{keyScalar.Value}'.", key.Start);
            }

            SkipFlowTrivia();

            YamlNode value;
            if (!IsEof && _input[_pos] == ':')
            {
                Advance();
                SkipFlowTrivia();
                if (IsEof || _input[_pos] is ',' or '}')
                {
                    YamlMark emptyMark = Mark();
                    value = new YamlScalar(string.Empty, YamlScalarStyle.Plain, emptyMark, emptyMark);
                }
                else
                {
                    value = ParseFlowNode(nextDepth);
                }
            }
            else if (!IsEof && _input[_pos] is ',' or '}')
            {
                YamlMark emptyMark = Mark();
                value = new YamlScalar(string.Empty, YamlScalarStyle.Plain, emptyMark, emptyMark);
            }
            else
            {
                throw new NanoYamlException("Expected ':' in flow mapping.", Mark());
            }

            entries.Add(new YamlMappingEntry(key, value));
            SkipFlowTrivia();

            if (IsEof)
            {
                throw new NanoYamlException("Unterminated flow mapping.", start);
            }

            if (_input[_pos] == ',')
            {
                Advance();
                SkipFlowTrivia();
                if (!IsEof && _input[_pos] == '}')
                {
                    Advance();
                    return new YamlMapping(entries, start, Mark(), anchor, tag);
                }

                continue;
            }

            if (_input[_pos] == '}')
            {
                Advance();
                return new YamlMapping(entries, start, Mark(), anchor, tag);
            }

            throw new NanoYamlException("Expected ',' or '}' in flow mapping.", Mark());
        }
    }

    private YamlNode ParseFlowNode(int depth)
    {
        SkipFlowTrivia();
        YamlMark start = Mark();
        string? anchor = null;
        string? tag = null;

        if (!IsEof && _input[_pos] is '&' or '!')
        {
            (anchor, tag) = ParseNodeProperties(null, null);
            SkipFlowTrivia();
        }

        if (IsEof)
        {
            throw new NanoYamlException("Unexpected end of input in flow collection.", start);
        }

        char c = _input[_pos];
        if (c == '[')
        {
            return ParseFlowSequence(depth, anchor, tag);
        }

        if (c == '{')
        {
            return ParseFlowMapping(depth, anchor, tag);
        }

        if (c == '*')
        {
            if (anchor is not null || tag is not null)
            {
                throw new NanoYamlException("Aliases cannot have anchors or tags.", Mark());
            }

            return ParseAlias();
        }

        if (c == '\'')
        {
            return ParseSingleQuotedScalar(anchor, tag);
        }

        if (c == '"')
        {
            return ParseDoubleQuotedScalar(anchor, tag);
        }

        if (c is ',' or ']' or '}' or ':')
        {
            if (anchor is not null || tag is not null)
            {
                return new YamlScalar(string.Empty, YamlScalarStyle.Plain, start, Mark(), anchor, tag);
            }

            throw new NanoYamlException($"Unexpected '{c}' in flow collection.", Mark());
        }

        return ParsePlainScalarFlow(anchor, tag);
    }

    private YamlScalar ParsePlainScalarFlow(string? anchor, string? tag)
    {
        ThrowIfReservedIndicator();
        YamlMark start = Mark();
        var sb = new StringBuilder();
        YamlMark end = ReadPlainLineSegment(sb, inFlow: true);

        while (!IsEof && IsLineBreak(_input[_pos]))
        {
            int savedPos = _pos;
            int savedLine = _line;
            int savedCol = _col;

            int emptyLines = 0;
            AdvanceLineBreak();
            while (true)
            {
                SkipHorizontalSpacesAndTabs();
                if (!IsEof && IsLineBreak(_input[_pos]))
                {
                    AdvanceLineBreak();
                    emptyLines++;
                    continue;
                }

                break;
            }

            if (
                IsEof
                || _input[_pos] is ',' or ']' or '}' or '#'
                || (_input[_pos] == ':' && IsFlowSeparatorOrEolOrEof(_pos + 1))
            )
            {
                _pos = savedPos;
                _line = savedLine;
                _col = savedCol;
                break;
            }

            if (emptyLines == 0)
            {
                sb.Append(' ');
            }
            else
            {
                sb.Append('\n', emptyLines);
            }

            end = ReadPlainLineSegment(sb, inFlow: true);
        }

        return new YamlScalar(sb.ToString(), YamlScalarStyle.Plain, start, end, anchor, tag);
    }

    private YamlScalar ParseSingleQuotedScalar(string? anchor, string? tag)
    {
        YamlMark start = Mark();
        Advance(); // consume opening '\''
        var sb = new StringBuilder();

        while (!IsEof)
        {
            char c = _input[_pos];
            if (c == '\'')
            {
                Advance();
                if (!IsEof && _input[_pos] == '\'')
                {
                    sb.Append('\'');
                    Advance();
                    continue;
                }

                return new YamlScalar(sb.ToString(), YamlScalarStyle.SingleQuoted, start, Mark(), anchor, tag);
            }

            if (IsLineBreak(c))
            {
                TrimTrailingHorizontalSpaces(sb);
                int emptyLines = ConsumeFoldedLineBreaks();
                if (emptyLines == 0)
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append('\n', emptyLines);
                }

                continue;
            }

            sb.Append(c);
            Advance();
        }

        throw new NanoYamlException("Unterminated single-quoted scalar.", start);
    }

    private YamlScalar ParseDoubleQuotedScalar(string? anchor, string? tag)
    {
        YamlMark start = Mark();
        Advance(); // consume opening '"'
        var sb = new StringBuilder();

        while (!IsEof)
        {
            char c = _input[_pos];
            if (c == '"')
            {
                Advance();
                return new YamlScalar(sb.ToString(), YamlScalarStyle.DoubleQuoted, start, Mark(), anchor, tag);
            }

            if (c == '\\')
            {
                Advance();
                if (IsEof)
                {
                    throw new NanoYamlException("Unterminated escape sequence in double-quoted scalar.", Mark());
                }

                if (IsLineBreak(_input[_pos]))
                {
                    AdvanceLineBreak();
                    SkipHorizontalSpacesAndTabs();
                    continue;
                }

                ReadEscapeSequence(sb);
                continue;
            }

            if (IsLineBreak(c))
            {
                TrimTrailingHorizontalSpaces(sb);
                int emptyLines = ConsumeFoldedLineBreaks();
                if (emptyLines == 0)
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append('\n', emptyLines);
                }

                continue;
            }

            sb.Append(c);
            Advance();
        }

        throw new NanoYamlException("Unterminated double-quoted scalar.", start);
    }

    private void ReadEscapeSequence(StringBuilder sb)
    {
        YamlMark escMark = Mark();
        char esc = _input[_pos];
        Advance();

        switch (esc)
        {
            case '0':
                sb.Append('\0');
                break;
            case 'a':
                sb.Append('\a');
                break;
            case 'b':
                sb.Append('\b');
                break;
            case 't':
            case '\t':
                sb.Append('\t');
                break;
            case 'n':
                sb.Append('\n');
                break;
            case 'v':
                sb.Append('\v');
                break;
            case 'f':
                sb.Append('\f');
                break;
            case 'r':
                sb.Append('\r');
                break;
            case 'e':
                sb.Append('\u001B');
                break;
            case ' ':
                sb.Append(' ');
                break;
            case '"':
                sb.Append('"');
                break;
            case '/':
                sb.Append('/');
                break;
            case '\\':
                sb.Append('\\');
                break;
            case 'N':
                sb.Append('\u0085');
                break;
            case '_':
                sb.Append('\u00A0');
                break;
            case 'L':
                sb.Append('\u2028');
                break;
            case 'P':
                sb.Append('\u2029');
                break;
            case 'x':
                sb.Append((char)ReadHexCodePoint(2, escMark));
                break;
            case 'u':
                sb.Append((char)ReadHexCodePoint(4, escMark));
                break;
            case 'U':
                int codePoint = ReadHexCodePoint(8, escMark);
                if (codePoint is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF))
                {
                    throw new NanoYamlException("Invalid Unicode code point in escape sequence.", escMark);
                }

                sb.Append(char.ConvertFromUtf32(codePoint));
                break;
            default:
                throw new NanoYamlException($"Unknown escape sequence '\\{esc}'.", escMark);
        }
    }

    private int ReadHexCodePoint(int digits, YamlMark escMark)
    {
        int value = 0;
        for (int i = 0; i < digits; i++)
        {
            if (IsEof)
            {
                throw new NanoYamlException("Incomplete hex escape sequence.", escMark);
            }

            char c = _input[_pos];
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => -1,
            };
            if (digit < 0)
            {
                throw new NanoYamlException("Invalid hex digit in escape sequence.", Mark());
            }

            value = (value << 4) | digit;
            Advance();
        }

        return value;
    }

    private YamlScalar ParseBlockScalar(int parentIndent, string? anchor, string? tag)
    {
        YamlMark start = Mark();
        bool folded = _input[_pos] == '>';
        YamlScalarStyle style = folded ? YamlScalarStyle.Folded : YamlScalarStyle.Literal;
        Advance();

        char chomp = '\0';
        int explicitIndent = 0;

        while (!IsEof && !IsLineBreak(_input[_pos]) && _input[_pos] is not (' ' or '\t' or '#'))
        {
            char c = _input[_pos];
            if (c is '-' or '+')
            {
                if (chomp != '\0')
                {
                    throw new NanoYamlException("Duplicate chomping indicator in block scalar header.", Mark());
                }

                chomp = c;
                Advance();
            }
            else if (c is >= '1' and <= '9')
            {
                if (explicitIndent != 0)
                {
                    throw new NanoYamlException("Duplicate indentation indicator in block scalar header.", Mark());
                }

                explicitIndent = c - '0';
                Advance();
            }
            else
            {
                throw new NanoYamlException($"Unexpected character '{c}' in block scalar header.", Mark());
            }
        }

        ExpectRestOfLineEmpty();

        int contentIndent = explicitIndent > 0 ? Math.Max(0, parentIndent) + explicitIndent : -1;
        var lines = new List<(string Text, bool MoreIndented)>();
        int trailingBlankLines = 0;
        YamlMark end = Mark();

        while (!IsEof)
        {
            int linePos = _pos;
            int lineNum = _line;
            int lineCol = _col;

            int spaces = 0;
            while (!IsEof && _input[_pos] == ' ')
            {
                Advance();
                spaces++;
            }

            if (IsEof || IsLineBreak(_input[_pos]))
            {
                if (!IsEof)
                {
                    AdvanceLineBreak();
                }

                if (contentIndent >= 0 && spaces > contentIndent)
                {
                    FlushTrailingBlanks(lines, ref trailingBlankLines);
                    lines.Add((new string(' ', spaces - contentIndent), true));
                }
                else
                {
                    trailingBlankLines++;
                }

                end = Mark();
                continue;
            }

            if (contentIndent < 0)
            {
                if (spaces <= parentIndent)
                {
                    _pos = linePos;
                    _line = lineNum;
                    _col = lineCol;
                    break;
                }

                contentIndent = spaces;
            }
            else if (spaces < contentIndent)
            {
                _pos = linePos;
                _line = lineNum;
                _col = lineCol;
                break;
            }

            FlushTrailingBlanks(lines, ref trailingBlankLines);

            int extraSpaces = spaces - contentIndent;
            int textStart = _pos - extraSpaces;
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                Advance();
            }

            string text = _input.Substring(textStart, _pos - textStart);
            lines.Add((text, extraSpaces > 0));
            end = Mark();

            if (!IsEof)
            {
                AdvanceLineBreak();
            }
        }

        var sb = new StringBuilder();
        if (lines.Count == 0)
        {
            if (chomp == '+')
            {
                sb.Append('\n', trailingBlankLines);
            }
        }
        else
        {
            if (!folded)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append('\n');
                    }

                    sb.Append(lines[i].Text);
                }
            }
            else
            {
                // The line break after a line folds away. Between two lines that are not more indented, it becomes a
                // space when nothing separates them, and nothing when empty lines do, which each stay a line break.
                // Around a more-indented line it stays a line break.
                int emptyLines = 0;
                bool seenContent = false;
                bool prevMore = false;
                foreach ((string text, bool more) in lines)
                {
                    if (text.Length == 0)
                    {
                        emptyLines++;
                        continue;
                    }

                    if (seenContent)
                    {
                        if (prevMore || more)
                        {
                            sb.Append('\n', emptyLines + 1);
                        }
                        else if (emptyLines > 0)
                        {
                            sb.Append('\n', emptyLines);
                        }
                        else
                        {
                            sb.Append(' ');
                        }
                    }
                    else
                    {
                        sb.Append('\n', emptyLines);
                    }

                    sb.Append(text);
                    emptyLines = 0;
                    seenContent = true;
                    prevMore = more;
                }
            }

            if (chomp == '+')
            {
                sb.Append('\n');
                sb.Append('\n', trailingBlankLines);
            }
            else if (chomp != '-')
            {
                sb.Append('\n');
            }
        }

        return new YamlScalar(sb.ToString(), style, start, end, anchor, tag);
    }

    private static void FlushTrailingBlanks(List<(string Text, bool MoreIndented)> lines, ref int trailingBlankLines)
    {
        for (int i = 0; i < trailingBlankLines; i++)
        {
            lines.Add((string.Empty, false));
        }

        trailingBlankLines = 0;
    }

    private (string? Anchor, string? Tag) ParseNodeProperties(string? existingAnchor, string? existingTag)
    {
        string? anchor = existingAnchor;
        string? tag = existingTag;

        while (!IsEof && _input[_pos] is '&' or '!')
        {
            if (_input[_pos] == '&')
            {
                if (anchor is not null)
                {
                    throw new NanoYamlException("A node cannot have more than one anchor.", Mark());
                }

                anchor = ReadAnchorName();
            }
            else
            {
                if (tag is not null)
                {
                    throw new NanoYamlException("A node cannot have more than one tag.", Mark());
                }

                tag = ReadTagName();
            }

            SkipHorizontalSpacesAndTabs();
        }

        return (anchor, tag);
    }

    private string ReadAnchorName()
    {
        YamlMark start = Mark();
        Advance(); // consume '&'
        int nameStart = _pos;
        while (!IsEof && IsAnchorChar(_input[_pos]))
        {
            Advance();
        }

        if (_pos == nameStart)
        {
            throw new NanoYamlException("Anchor name cannot be empty.", start);
        }

        return _input.Substring(nameStart, _pos - nameStart);
    }

    private string ReadTagName()
    {
        int tagStart = _pos;
        Advance(); // consume '!'

        if (!IsEof && _input[_pos] == '<')
        {
            Advance();
            while (!IsEof && _input[_pos] != '>' && !IsLineBreak(_input[_pos]))
            {
                Advance();
            }

            if (IsEof || _input[_pos] != '>')
            {
                throw new NanoYamlException("Unterminated verbatim tag.", Mark());
            }

            Advance();
            return _input.Substring(tagStart, _pos - tagStart);
        }

        while (
            !IsEof && !IsWhitespaceOrLineBreak(_input[_pos]) && _input[_pos] is not (',' or '[' or ']' or '{' or '}')
        )
        {
            Advance();
        }

        return _input.Substring(tagStart, _pos - tagStart);
    }

    private YamlAlias ParseAlias()
    {
        YamlMark start = Mark();
        Advance(); // consume '*'
        int nameStart = _pos;
        while (!IsEof && IsAnchorChar(_input[_pos]))
        {
            Advance();
        }

        if (_pos == nameStart)
        {
            throw new NanoYamlException("Alias name cannot be empty.", start);
        }

        return new YamlAlias(_input.Substring(nameStart, _pos - nameStart), start, Mark());
    }

    private bool IsBlockMappingLine()
    {
        int savedPos = _pos;
        int savedLine = _line;
        int savedCol = _col;

        try
        {
            if (IsEof || IsBlockSequenceIndicator() || IsExplicitKeyIndicator())
            {
                return false;
            }

            char c = _input[_pos];
            if (c is '[' or '{' or '|' or '>' or '#')
            {
                return false;
            }

            // Skip optional key properties (&anchor / !tag) on the same line.
            while (!IsEof && _input[_pos] is '&' or '!')
            {
                Advance();
                while (!IsEof && !IsWhitespaceOrLineBreak(_input[_pos]))
                {
                    Advance();
                }

                SkipHorizontalSpacesAndTabs();
                if (IsEof || IsLineBreak(_input[_pos]) || _input[_pos] == '#')
                {
                    return false;
                }
            }

            c = _input[_pos];
            if (c == '\'')
            {
                Advance();
                while (!IsEof && !IsLineBreak(_input[_pos]))
                {
                    if (_input[_pos] == '\'')
                    {
                        Advance();
                        if (!IsEof && _input[_pos] == '\'')
                        {
                            Advance();
                            continue;
                        }

                        break;
                    }

                    Advance();
                }
            }
            else if (c == '"')
            {
                Advance();
                while (!IsEof && !IsLineBreak(_input[_pos]))
                {
                    if (_input[_pos] == '\\')
                    {
                        Advance();
                        if (!IsEof)
                        {
                            Advance();
                        }

                        continue;
                    }

                    if (_input[_pos] == '"')
                    {
                        Advance();
                        break;
                    }

                    Advance();
                }
            }
            else if (c == '*')
            {
                Advance();
                while (!IsEof && IsAnchorChar(_input[_pos]))
                {
                    Advance();
                }
            }
            else
            {
                int keyStart = _pos;
                while (!IsEof && !IsLineBreak(_input[_pos]))
                {
                    if (_input[_pos] == ':' && IsWhitespaceOrLineBreakOrEof(_pos + 1))
                    {
                        return _pos > keyStart;
                    }

                    if (_input[_pos] == '#' && _pos > keyStart && _input[_pos - 1] is ' ' or '\t')
                    {
                        return false;
                    }

                    Advance();
                }

                return false;
            }

            SkipHorizontalSpacesAndTabs();
            return !IsEof && _input[_pos] == ':' && IsWhitespaceOrLineBreakOrEof(_pos + 1);
        }
        finally
        {
            _pos = savedPos;
            _line = savedLine;
            _col = savedCol;
        }
    }

    private void ThrowIfReservedIndicator()
    {
        if (!IsEof && _input[_pos] is '@' or '`')
        {
            throw new NanoYamlException($"'{_input[_pos]}' is reserved and cannot start a plain scalar.", Mark());
        }
    }

    private int EnterContainer(int depth, YamlMark start)
    {
        int nextDepth = depth + 1;
        if (nextDepth > _options.MaxDepth)
        {
            throw new NanoYamlException(
                $"Nesting depth exceeds maximum of {_options.MaxDepth}.",
                start,
                _options.MaxDepth
            );
        }

        return nextDepth;
    }

    private int SkipBlankLinesAndComments()
    {
        while (!IsEof)
        {
            int spaces = 0;
            while (!IsEof && _input[_pos] == ' ')
            {
                Advance();
                spaces++;
            }

            if (!IsEof && _input[_pos] == '\t')
            {
                YamlMark tabMark = Mark();
                while (!IsEof && _input[_pos] is ' ' or '\t')
                {
                    Advance();
                }

                if (IsEof)
                {
                    return 0;
                }

                if (IsLineBreak(_input[_pos]))
                {
                    AdvanceLineBreak();
                    continue;
                }

                if (_input[_pos] == '#')
                {
                    SkipCommentAndLineBreak();
                    continue;
                }

                throw new NanoYamlException("Tabs cannot be used for indentation.", tabMark);
            }

            if (IsEof)
            {
                return 0;
            }

            if (IsLineBreak(_input[_pos]))
            {
                AdvanceLineBreak();
                continue;
            }

            if (_input[_pos] == '#')
            {
                SkipCommentAndLineBreak();
                continue;
            }

            return _col - 1;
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
                Advance();
            }
            else if (IsLineBreak(c))
            {
                AdvanceLineBreak();
            }
            else if (c == '#')
            {
                while (!IsEof && !IsLineBreak(_input[_pos]))
                {
                    Advance();
                }
            }
            else
            {
                break;
            }
        }
    }

    private void ExpectRestOfLineEmpty()
    {
        SkipHorizontalSpacesAndTabs();
        if (IsEof)
        {
            return;
        }

        if (_input[_pos] == '#' || IsLineBreak(_input[_pos]))
        {
            SkipCommentAndLineBreak();
            return;
        }

        throw new NanoYamlException($"Unexpected trailing content '{_input[_pos]}'.", Mark());
    }

    private void SkipCommentAndLineBreak()
    {
        SkipHorizontalSpacesAndTabs();
        if (!IsEof && _input[_pos] == '#')
        {
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                Advance();
            }
        }

        if (!IsEof && IsLineBreak(_input[_pos]))
        {
            AdvanceLineBreak();
        }
    }

    private int ConsumeFoldedLineBreaks()
    {
        AdvanceLineBreak();
        int emptyLines = 0;
        while (!IsEof)
        {
            SkipHorizontalSpacesAndTabs();
            if (!IsEof && IsLineBreak(_input[_pos]))
            {
                AdvanceLineBreak();
                emptyLines++;
                continue;
            }

            break;
        }

        return emptyLines;
    }

    private static void TrimTrailingHorizontalSpaces(StringBuilder sb)
    {
        while (sb.Length > 0 && sb[sb.Length - 1] is ' ' or '\t')
        {
            sb.Length--;
        }
    }

    private void SkipHorizontalSpacesAndTabs()
    {
        while (!IsEof && _input[_pos] is ' ' or '\t')
        {
            Advance();
        }
    }

    private bool IsBlockSequenceIndicator() => !IsEof && _input[_pos] == '-' && IsWhitespaceOrLineBreakOrEof(_pos + 1);

    private bool IsExplicitKeyIndicator() => !IsEof && _input[_pos] == '?' && IsWhitespaceOrLineBreakOrEof(_pos + 1);

    private bool IsDocumentStartMarker() => IsMarker("---");

    private bool IsDocumentEndMarker() => IsMarker("...");

    private bool IsMarker(string marker) =>
        _pos + 3 <= _length
        && _input[_pos] == marker[0]
        && _input[_pos + 1] == marker[1]
        && _input[_pos + 2] == marker[2]
        && IsWhitespaceOrLineBreakOrEof(_pos + 3);

    private bool IsWhitespaceOrLineBreakOrEof(int index) => index >= _length || IsWhitespaceOrLineBreak(_input[index]);

    private bool IsFlowSeparatorOrEolOrEof(int index) =>
        index >= _length || IsWhitespaceOrLineBreak(_input[index]) || _input[index] is ',' or ']' or '}';

    private static bool IsWhitespaceOrLineBreak(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool IsLineBreak(char c) => c is '\r' or '\n';

    private static bool IsAnchorChar(char c) =>
        !IsWhitespaceOrLineBreak(c) && c is not (',' or '[' or ']' or '{' or '}');

    private bool IsEof => _pos >= _length;

    private YamlMark Mark() => new(_pos, _line, _col);

    private void Advance()
    {
        if (_input[_pos] == '\r')
        {
            _pos++;
            if (_pos < _length && _input[_pos] == '\n')
            {
                _pos++;
            }

            _line++;
            _col = 1;
        }
        else if (_input[_pos] == '\n')
        {
            _pos++;
            _line++;
            _col = 1;
        }
        else
        {
            _pos++;
            _col++;
        }
    }

    private void Advance(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Advance();
        }
    }

    private void AdvanceLineBreak()
    {
        if (_input[_pos] == '\r')
        {
            _pos++;
            if (_pos < _length && _input[_pos] == '\n')
            {
                _pos++;
            }
        }
        else
        {
            _pos++;
        }

        _line++;
        _col = 1;
    }
}
