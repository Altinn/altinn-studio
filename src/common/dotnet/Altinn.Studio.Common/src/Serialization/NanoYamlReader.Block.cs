namespace Altinn.Studio.Common.Serialization;

// Block style: mappings and sequences that indentation gives their structure.
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class NanoYamlReader
{
    // Reads the node that starts at pos, the first content of a line indented by indent. What the node is a value
    // of is indented by parentIndent, which a scalar over several lines must stay to the right of.
    private int ReadBlockNode(int indent, int parentIndent, int depth, int properties)
    {
        int start = _pos;

        if (IsBlockSequenceIndicator())
        {
            return ReadBlockSequence(indent, depth, properties, start);
        }

        if (IsExplicitKeyIndicator())
        {
            return NoNode(NanoReadErrorKind.Unsupported, "Explicit mapping keys are not supported.", _pos);
        }

        char c = _input[_pos];
        if (c is '[' or '{')
        {
            int flow = c == '[' ? ReadFlowSequence(depth, properties) : ReadFlowMapping(depth, properties);
            return flow >= 0 && ExpectRestOfLineEmpty() ? flow : Failed;
        }

        if (c == '*')
        {
            if (properties >= 0)
            {
                return NoNode("Aliases cannot have anchors or tags.", _pos);
            }

            int alias = ReadAlias();
            if (alias < 0)
            {
                return Failed;
            }

            SkipSpacesAndTabs();
            if (AtMappingColon)
            {
                return ReadBlockMapping(indent, depth, properties: -1, start, alias);
            }

            return ExpectRestOfLineEmpty() ? alias : Failed;
        }

        if (c is '|' or '>')
        {
            return ReadBlockScalar(parentIndent, properties);
        }

        if (c is '&' or '!')
        {
            // The anchor or tag is the first key's when the line is a mapping's, and otherwise this node's.
            if (IsBlockMappingLine())
            {
                return ReadBlockMapping(indent, depth, properties, start, firstKey: -1);
            }

            if (!ReadNodeProperties(ref properties))
            {
                return Failed;
            }

            SkipSpacesAndTabs();
            if (!AtEndOfLine)
            {
                return ReadBlockNode(indent, parentIndent, depth, properties);
            }

            int emptyEnd = _pos;
            SkipCommentAndLineBreak();
            int nextIndent = SkipBlankLinesAndComments();
            if (nextIndent < 0)
            {
                return Failed;
            }

            return !AtEndOfDocument(nextIndent) && nextIndent >= indent
                ? ReadBlockNode(nextIndent, parentIndent, depth, properties)
                : AddEmptyScalar(emptyEnd, properties);
        }

        if (c is '\'' or '"')
        {
            int keyLine = _lineStart;
            int scalar = c == '\'' ? ReadSingleQuotedScalar(properties: -1) : ReadDoubleQuotedScalar(properties: -1);
            if (scalar < 0)
            {
                return Failed;
            }

            SkipSpacesAndTabs();
            if (AtMappingColon)
            {
                return _lineStart == keyLine
                    ? ReadBlockMapping(indent, depth, properties, start, scalar)
                    : NoNode(KeyOverLines, start);
            }

            Nodes[scalar].Properties = properties;
            return ExpectRestOfLineEmpty() ? scalar : Failed;
        }

        // A plain scalar, or the first key of a mapping. The first line tells which, in one scan.
        if (!CheckPlainScalarStart() || !ScanPlainLine(inFlow: false, stopAtColon: true, out int end, out bool colon))
        {
            return Failed;
        }

        if (colon)
        {
            int firstKey = AddScalar(NanoYamlScalarStyle.Plain, start, end, textStart: -1, properties: -1);
            return ReadBlockMapping(indent, depth, properties, start, firstKey);
        }

        return FinishPlainScalar(parentIndent, start, end, properties);
    }

    // Reads a mapping whose keys are indented by indent. Its first key is read already when firstKey is one.
    private int ReadBlockMapping(int indent, int depth, int properties, int start, int firstKey)
    {
        if (!Enter(depth, start, out int nextDepth))
        {
            return Failed;
        }

        int mapping = AddContainer(NanoYamlType.Mapping, start, properties);
        int last = -1;
        int count = 0;
        int end = start;

        if (firstKey >= 0 && !ReadMappingEntry(mapping, firstKey, indent, nextDepth, ref last, ref count, ref end))
        {
            return Failed;
        }

        while (true)
        {
            int currentIndent = SkipBlankLinesAndComments();
            if (currentIndent < 0)
            {
                return Failed;
            }

            if (AtEndOfDocument(currentIndent) || currentIndent < indent)
            {
                break;
            }

            if (currentIndent > indent)
            {
                return NoNode(NanoReadErrorKind.Indentation, "Unexpected indentation in mapping.", _pos);
            }

            if (IsBlockSequenceIndicator())
            {
                break;
            }

            if (IsExplicitKeyIndicator())
            {
                return NoNode(NanoReadErrorKind.Unsupported, "Explicit mapping keys are not supported.", _pos);
            }

            int key = ReadBlockMappingKey();
            if (key < 0)
            {
                return Failed;
            }

            SkipSpacesAndTabs();
            if (!ReadMappingEntry(mapping, key, indent, nextDepth, ref last, ref count, ref end))
            {
                return Failed;
            }
        }

        ref Node node = ref Nodes[mapping];
        node.End = end;
        node.Payload = count;
        return CheckDuplicateKeys(mapping) ? mapping : Failed;
    }

    // Reads the colon and the value after a key, and adds both to the mapping.
    private bool ReadMappingEntry(int mapping, int key, int indent, int depth, ref int last, ref int count, ref int end)
    {
        if (!AtMappingColon)
        {
            return Fail(NanoReadErrorKind.MissingColon, "Expected ':' after mapping key.", _pos);
        }

        _pos++;
        SkipSpacesAndTabs();

        int value = ReadBlockValueAfterIndicator(indent, depth, isMappingValue: true);
        if (value < 0)
        {
            return false;
        }

        Link(mapping, ref last, key);
        Link(mapping, ref last, value);
        count++;
        end = Nodes[value].End;
        return true;
    }

    private int ReadBlockSequence(int indent, int depth, int properties, int start)
    {
        if (!Enter(depth, start, out int nextDepth))
        {
            return Failed;
        }

        int sequence = AddContainer(NanoYamlType.Sequence, start, properties);
        int last = -1;
        int count = 0;
        int end = start;

        while (true)
        {
            int currentIndent = SkipBlankLinesAndComments();
            if (currentIndent < 0)
            {
                return Failed;
            }

            if (AtEndOfDocument(currentIndent) || currentIndent < indent)
            {
                break;
            }

            if (currentIndent > indent)
            {
                return NoNode(NanoReadErrorKind.Indentation, "Unexpected indentation in sequence.", _pos);
            }

            if (!IsBlockSequenceIndicator())
            {
                break;
            }

            _pos++;
            SkipSpacesAndTabs();

            int item = ReadBlockValueAfterIndicator(indent, nextDepth, isMappingValue: false);
            if (item < 0)
            {
                return Failed;
            }

            Link(sequence, ref last, item);
            count++;
            end = Nodes[item].End;
        }

        ref Node node = ref Nodes[sequence];
        node.End = end;
        node.Payload = count;
        return sequence;
    }

    // Reads the value after "key:" or "-", which is on the same line, on the lines below, or not there.
    private int ReadBlockValueAfterIndicator(int parentIndent, int depth, bool isMappingValue)
    {
        int properties = -1;

        if (!IsEof && _input[_pos] is '&' or '!')
        {
            // Before the first key of a compact mapping, the anchor or tag is that key's and not the mapping's.
            if (IsBlockMappingLine())
            {
                return isMappingValue
                    ? NoCollectionOnThisLine("mapping", afterDocumentMarker: false, _pos)
                    : ReadBlockMapping(CurrentIndent, depth, properties: -1, _pos, firstKey: -1);
            }

            if (!ReadNodeProperties(ref properties))
            {
                return Failed;
            }

            SkipSpacesAndTabs();
        }

        return AtEndOfLine
            ? ReadBlockValueBelow(parentIndent, depth, isMappingValue, properties)
            : ReadBlockValueOnSameLine(parentIndent, depth, isMappingValue, properties);
    }

    // Reads the value on the lines below pos, which is at the end of the line of its "key:" or "-".
    private int ReadBlockValueBelow(int parentIndent, int depth, bool isMappingValue, int properties)
    {
        int emptyEnd = _pos;
        SkipCommentAndLineBreak();
        int nextIndent = SkipBlankLinesAndComments();
        if (nextIndent < 0)
        {
            return Failed;
        }

        if (AtEndOfDocument(nextIndent))
        {
            return AddEmptyScalar(emptyEnd, properties);
        }

        if (nextIndent > parentIndent)
        {
            return ReadBlockNode(nextIndent, parentIndent, depth, properties);
        }

        // A sequence that is a mapping's value may be indented as much as its key.
        if (isMappingValue && nextIndent == parentIndent && IsBlockSequenceIndicator())
        {
            return ReadBlockSequence(nextIndent, depth, properties, _pos);
        }

        return AddEmptyScalar(emptyEnd, properties);
    }

    // After "- " a compact mapping or sequence may follow on the same line, but after "key: " and after "--- " YAML
    // allows neither, so "a: b: c", "a: - b" and "--- a: b" are problems rather than a mapping or sequence.
    private int ReadBlockValueOnSameLine(
        int parentIndent,
        int depth,
        bool isMappingValue,
        int properties,
        bool afterDocumentMarker = false
    )
    {
        if (_input[_pos] is '&' or '!')
        {
            if (!ReadNodeProperties(ref properties))
            {
                return Failed;
            }

            SkipSpacesAndTabs();
            if (AtEndOfLine)
            {
                return ReadBlockValueBelow(parentIndent, depth, isMappingValue, properties);
            }
        }

        char c = _input[_pos];
        if (c is '[' or '{')
        {
            int flow = c == '[' ? ReadFlowSequence(depth, properties) : ReadFlowMapping(depth, properties);
            return flow >= 0 && ExpectRestOfLineEmpty() ? flow : Failed;
        }

        if (c == '*')
        {
            if (properties >= 0)
            {
                return NoNode("Aliases cannot have anchors or tags.", _pos);
            }

            int alias = ReadAlias();
            return alias >= 0 && ExpectRestOfLineEmpty() ? alias : Failed;
        }

        if (c is '|' or '>')
        {
            return ReadBlockScalar(parentIndent, properties);
        }

        int start = _pos;
        int itemIndent = CurrentIndent;
        if (IsBlockSequenceIndicator())
        {
            return isMappingValue || afterDocumentMarker
                ? NoCollectionOnThisLine("block sequence", afterDocumentMarker, _pos)
                : ReadBlockSequence(itemIndent, depth, properties, start);
        }

        if (c is '\'' or '"')
        {
            int keyLine = _lineStart;
            int scalar = c == '\'' ? ReadSingleQuotedScalar(properties: -1) : ReadDoubleQuotedScalar(properties: -1);
            if (scalar < 0)
            {
                return Failed;
            }

            SkipSpacesAndTabs();
            if (AtMappingColon)
            {
                if (isMappingValue || afterDocumentMarker)
                {
                    return NoCollectionOnThisLine("mapping", afterDocumentMarker, start);
                }

                return _lineStart == keyLine
                    ? ReadBlockMapping(itemIndent, depth, properties, start, scalar)
                    : NoNode(KeyOverLines, start);
            }

            Nodes[scalar].Properties = properties;
            return ExpectRestOfLineEmpty() ? scalar : Failed;
        }

        // A plain scalar, or after "- " the first key of a compact mapping.
        if (!CheckPlainScalarStart() || !ScanPlainLine(inFlow: false, stopAtColon: true, out int end, out bool colon))
        {
            return Failed;
        }

        if (colon)
        {
            if (isMappingValue || afterDocumentMarker)
            {
                return NoCollectionOnThisLine("mapping", afterDocumentMarker, start);
            }

            int firstKey = AddScalar(NanoYamlScalarStyle.Plain, start, end, textStart: -1, properties: -1);
            return ReadBlockMapping(itemIndent, depth, properties, start, firstKey);
        }

        return FinishPlainScalar(parentIndent, start, end, properties);
    }

    // After a key, it is most often a string that needs quotes, such as one with a colon and a space in it.
    private int NoCollectionOnThisLine(string collection, bool afterDocumentMarker, int position) =>
        afterDocumentMarker
            ? NoNode($"A {collection} cannot start on the line of the document marker.", position)
            : NoNode(
                NanoReadErrorKind.NeedsQuotes,
                $"A {collection} cannot start on the same line as its key.",
                position
            );

    // A key in a block mapping is written on one line, which YAML asks of every key that has no "? " before it.
    private const string KeyOverLines = "A mapping key cannot span lines.";

    private int ReadBlockMappingKey()
    {
        int properties = -1;
        if (!IsEof && _input[_pos] is '&' or '!')
        {
            if (!ReadNodeProperties(ref properties))
            {
                return Failed;
            }

            SkipSpacesAndTabs();
        }

        if (IsEof)
        {
            return NoNode("Unexpected end of input while reading mapping key.", _pos);
        }

        int keyStart = _pos;
        int keyLine = _lineStart;
        switch (_input[_pos])
        {
            case '\'':
            case '"':
                int quoted =
                    _input[_pos] == '\'' ? ReadSingleQuotedScalar(properties) : ReadDoubleQuotedScalar(properties);
                return quoted < 0 || _lineStart == keyLine ? quoted : NoNode(KeyOverLines, keyStart);
            case '*':
                return properties < 0 ? ReadAlias() : NoNode("Aliases cannot have anchors or tags.", _pos);
            case '[':
            case '{':
                return NoNode(
                    NanoReadErrorKind.Unsupported,
                    "A mapping or sequence as a mapping key is not supported.",
                    _pos
                );
            default:
                int start = _pos;
                return CheckPlainScalarStart() && ScanPlainLine(inFlow: false, stopAtColon: true, out int end, out _)
                    ? AddScalar(NanoYamlScalarStyle.Plain, start, end, textStart: -1, properties)
                    : Failed;
        }
    }

    // Whether the line at pos is "key: ...", looking ahead without reading it.
    private bool IsBlockMappingLine()
    {
        int savedPos = _pos;
        bool result = LooksLikeBlockMappingLine();
        _pos = savedPos;
        return result;
    }

    private bool LooksLikeBlockMappingLine()
    {
        if (IsEof || IsBlockSequenceIndicator() || IsExplicitKeyIndicator())
        {
            return false;
        }

        if (_input[_pos] is '[' or '{' or '|' or '>' or '#')
        {
            return false;
        }

        // Anchors and tags before the key.
        bool hasProperties = false;
        while (!IsEof && _input[_pos] is '&' or '!')
        {
            hasProperties = true;
            _pos++;
            while (!IsEof && !IsSpaceOrLineBreak(_input[_pos]))
            {
                _pos++;
            }

            SkipSpacesAndTabs();
            if (AtEndOfLine)
            {
                return false;
            }
        }

        char c = _input[_pos];
        if (c is '[' or '{' or '|' or '>')
        {
            return false;
        }

        if (c == '\'')
        {
            _pos++;
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                if (_input[_pos++] != '\'')
                {
                    continue;
                }

                // Two of them are one in the text, and not the end.
                if (IsEof || _input[_pos] != '\'')
                {
                    break;
                }

                _pos++;
            }
        }
        else if (c == '"')
        {
            _pos++;
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                char quoted = _input[_pos++];
                if (quoted == '"')
                {
                    break;
                }

                if (quoted == '\\' && !IsEof)
                {
                    _pos++;
                }
            }
        }
        else if (c == '*')
        {
            _pos++;
            while (!IsEof && IsAnchorChar(_input[_pos]))
            {
                _pos++;
            }
        }
        else
        {
            int keyStart = _pos;
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                if (_input[_pos] == ':' && IsSpaceOrLineBreakOrEof(_pos + 1))
                {
                    // A key that is left out counts only after an anchor or tag.
                    return _pos > keyStart || hasProperties;
                }

                if (_input[_pos] == '#' && _pos > keyStart && _input[_pos - 1] is ' ' or '\t')
                {
                    return false;
                }

                _pos++;
            }

            return false;
        }

        SkipSpacesAndTabs();
        return AtMappingColon;
    }
}
