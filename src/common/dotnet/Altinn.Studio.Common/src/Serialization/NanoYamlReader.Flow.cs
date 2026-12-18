namespace Altinn.Studio.Common.Serialization;

// Flow style: mappings and sequences in braces and brackets, as JSON writes them.
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class NanoYamlReader
{
    private int ReadFlowSequence(int depth, int properties)
    {
        int start = _pos;
        if (!Enter(depth, start, out int nextDepth))
        {
            return Failed;
        }

        int sequence = AddContainer(NanoYamlType.Sequence, start, properties);
        int last = -1;
        int count = 0;

        _pos++;
        SkipFlowTrivia();
        while (IsEof || _input[_pos] != ']')
        {
            if (IsEof)
            {
                return NoNode(NanoReadErrorKind.UnterminatedCollection, "Unterminated flow sequence.", start);
            }

            int item = ReadFlowNode(nextDepth);
            if (item < 0)
            {
                return Failed;
            }

            Link(sequence, ref last, item);
            count++;
            SkipFlowTrivia();

            if (IsEof)
            {
                return NoNode(NanoReadErrorKind.UnterminatedCollection, "Unterminated flow sequence.", start);
            }

            if (_input[_pos] == ',')
            {
                _pos++;
                SkipFlowTrivia();
            }
            else if (_input[_pos] != ']')
            {
                return NoNode(NanoReadErrorKind.MissingSeparator, "Expected ',' or ']' in flow sequence.", _pos);
            }
        }

        _pos++;
        ref Node node = ref Nodes[sequence];
        node.End = _pos;
        node.Payload = count;
        return sequence;
    }

    private int ReadFlowMapping(int depth, int properties)
    {
        int start = _pos;
        if (!Enter(depth, start, out int nextDepth))
        {
            return Failed;
        }

        int mapping = AddContainer(NanoYamlType.Mapping, start, properties);
        int last = -1;
        int count = 0;

        _pos++;
        SkipFlowTrivia();
        while (IsEof || _input[_pos] != '}')
        {
            if (IsEof)
            {
                return NoNode(NanoReadErrorKind.UnterminatedCollection, "Unterminated flow mapping.", start);
            }

            int key = ReadFlowNode(nextDepth);
            if (key < 0)
            {
                return Failed;
            }

            SkipFlowTrivia();

            // A key may stand without a value, which is then empty.
            int value;
            if (!IsEof && _input[_pos] == ':')
            {
                _pos++;
                SkipFlowTrivia();
                value = IsEof || _input[_pos] is ',' or '}' ? AddEmptyScalar(_pos, -1) : ReadFlowNode(nextDepth);
                if (value < 0)
                {
                    return Failed;
                }
            }
            else if (!IsEof && _input[_pos] is ',' or '}')
            {
                value = AddEmptyScalar(_pos, -1);
            }
            else
            {
                return NoNode(NanoReadErrorKind.MissingColon, "Expected ':' in flow mapping.", _pos);
            }

            Link(mapping, ref last, key);
            Link(mapping, ref last, value);
            count++;
            SkipFlowTrivia();

            if (IsEof)
            {
                return NoNode(NanoReadErrorKind.UnterminatedCollection, "Unterminated flow mapping.", start);
            }

            if (_input[_pos] == ',')
            {
                _pos++;
                SkipFlowTrivia();
            }
            else if (_input[_pos] != '}')
            {
                return NoNode(NanoReadErrorKind.MissingSeparator, "Expected ',' or '}' in flow mapping.", _pos);
            }
        }

        _pos++;
        ref Node node = ref Nodes[mapping];
        node.End = _pos;
        node.Payload = count;
        return CheckDuplicateKeys(mapping) ? mapping : Failed;
    }

    private int ReadFlowNode(int depth)
    {
        SkipFlowTrivia();
        int start = _pos;
        int properties = -1;

        // An anchor and a tag may stand on different lines, so they are read until neither is next.
        while (!IsEof && _input[_pos] is '&' or '!')
        {
            if (!ReadNodeProperties(ref properties))
            {
                return Failed;
            }

            SkipFlowTrivia();
        }

        if (IsEof)
        {
            return NoNode(
                NanoReadErrorKind.UnterminatedCollection,
                "Unexpected end of input in flow collection.",
                start
            );
        }

        char c = _input[_pos];
        switch (c)
        {
            case '[':
                return ReadFlowSequence(depth, properties);
            case '{':
                return ReadFlowMapping(depth, properties);
            case '*':
                return properties < 0 ? ReadAlias() : NoNode("Aliases cannot have anchors or tags.", _pos);
            case '\'':
                return ReadSingleQuotedScalar(properties);
            case '"':
                return ReadDoubleQuotedScalar(properties);
            case ',':
            case ']':
            case '}':
            case ':':
                // An anchor or tag with nothing after it is an empty value.
                return properties >= 0
                    ? AddEmptyScalar(_pos, properties)
                    : NoNode($"Unexpected '{c}' in flow collection.", _pos);
            default:
                return ReadPlainScalarInFlow(properties);
        }
    }

    private int ReadPlainScalarInFlow(int properties)
    {
        int start = _pos;
        if (!CheckPlainScalarStart() || !ScanPlainLine(inFlow: true, stopAtColon: true, out int firstEnd, out _))
        {
            return Failed;
        }

        int end = firstEnd;
        int textStart = -1;

        // The scalar goes on over line breaks until something ends it.
        while (!IsEof && IsLineBreak(_input[_pos]))
        {
            int savedPos = _pos;
            int savedLineStart = _lineStart;
            int emptyLines = ConsumeFoldedLineBreaks();

            if (
                IsEof
                || _input[_pos] is ',' or ']' or '}' or '#'
                || (_input[_pos] == ':' && IsFlowSeparatorOrEolOrEof(_pos + 1))
            )
            {
                _pos = savedPos;
                _lineStart = savedLineStart;
                break;
            }

            if (textStart < 0)
            {
                textStart = _textLength;
                Append(start, firstEnd - start);
            }

            if (emptyLines == 0)
            {
                Append(' ');
            }
            else
            {
                Append('\n', emptyLines);
            }

            int lineStart = _pos;
            if (!ScanPlainLine(inFlow: true, stopAtColon: true, out end, out _))
            {
                return Failed;
            }

            Append(lineStart, end - lineStart);
        }

        return AddScalar(NanoYamlScalarStyle.Plain, start, end, textStart, properties);
    }
}
