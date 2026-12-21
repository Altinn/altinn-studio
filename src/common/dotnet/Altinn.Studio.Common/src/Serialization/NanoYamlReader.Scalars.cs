using System;

namespace Altinn.Studio.Common.Serialization;

// Scalars, and the anchors, tags and aliases a node can have or be. A scalar whose text is not a slice of the source,
// because it has escapes or spans lines, has its text written to the text buffer as it is read.
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class NanoYamlReader
{
    // A plain scalar cannot start with a character that YAML gives a meaning there.
    private bool CheckPlainScalarStart()
    {
        if (IsEof)
        {
            return true;
        }

        if (IsExplicitKeyIndicator())
        {
            return Fail(NanoReadErrorKind.Unsupported, "Explicit mapping keys are not supported.", _pos);
        }

        char c = _input[_pos];
        if (c is '@' or '`')
        {
            return Fail(NanoReadErrorKind.NeedsQuotes, $"'{c}' is reserved and cannot start a plain scalar.", _pos);
        }

        return c is not ('[' or ']' or '{' or '}' or ',' or '%' or '|' or '>')
            || Fail(NanoReadErrorKind.NeedsQuotes, $"'{c}' cannot start a plain scalar.", _pos);
    }

    // Scans the part of a plain scalar that is on this line. It ends before a comment, before the colon of a mapping
    // key, and in flow style before what separates items.
    private bool ScanPlainLine(bool inFlow, bool stopAtColon, out int end, out bool colon)
    {
        int lineStart = _pos;
        end = _pos;
        colon = false;

        while (!IsEof && !IsLineBreak(_input[_pos]))
        {
            char c = _input[_pos];
            if (c == '#' && _pos > lineStart && _input[_pos - 1] is ' ' or '\t')
            {
                break;
            }

            if (inFlow && c is ',' or ']' or '}')
            {
                break;
            }

            if (c == ':' && (inFlow ? IsFlowSeparatorOrEolOrEof(_pos + 1) : IsSpaceOrLineBreakOrEof(_pos + 1)))
            {
                if (inFlow || stopAtColon)
                {
                    colon = true;
                    break;
                }

                return Fail("Unexpected ':' in plain scalar.", _pos);
            }

            _pos++;
            if (c is not (' ' or '\t'))
            {
                end = _pos;
            }
        }

        return true;
    }

    // Reads the lines a plain scalar goes on over, after its first line, which ended at firstEnd.
    private int FinishPlainScalar(int parentIndent, int start, int firstEnd, int properties)
    {
        int end = firstEnd;
        int textStart = -1;

        while (true)
        {
            int savedPos = _pos;
            int savedLineStart = _lineStart;

            // A comment ends the scalar, which then cannot go on in the lines after it.
            SkipSpacesAndTabs();
            bool comment = !IsEof && _input[_pos] == '#';
            SkipCommentAndLineBreak();
            if (comment)
            {
                break;
            }

            // The next line that has content, and how many empty lines come before it.
            int emptyLines = 0;
            int nextIndent = -1;
            while (!IsEof)
            {
                int spaces = 0;
                while (!IsEof && _input[_pos] == ' ')
                {
                    _pos++;
                    spaces++;
                }

                if (!IsEof && _input[_pos] == '\t')
                {
                    int tab = _pos;
                    SkipSpacesAndTabs();
                    if (!AtEndOfLine)
                    {
                        return NoNode(NanoReadErrorKind.TabIndentation, "Tabs cannot be used for indentation.", tab);
                    }
                }

                if (IsEof || _input[_pos] == '#')
                {
                    break;
                }

                if (!IsLineBreak(_input[_pos]))
                {
                    nextIndent = spaces;
                    break;
                }

                AdvanceLineBreak();
                emptyLines++;
            }

            if (
                nextIndent <= parentIndent
                || (nextIndent == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker()))
                || IsBlockSequenceIndicator()
                || IsBlockMappingLine()
            )
            {
                _pos = savedPos;
                _lineStart = savedLineStart;
                SkipCommentAndLineBreak();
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
            if (!ScanPlainLine(inFlow: false, stopAtColon: false, out end, out _))
            {
                return Failed;
            }

            Append(lineStart, end - lineStart);
        }

        return AddScalar(NanoYamlScalarStyle.Plain, start, end, textStart, properties);
    }

    private int ReadSingleQuotedScalar(int properties)
    {
        int start = _pos;
        _pos++;
        int contentStart = _pos;

        // On one line and with no '' in it, the text is a slice of the source.
        while (!IsEof)
        {
            char c = _input[_pos];
            if (IsLineBreak(c) || (c == '\'' && _pos + 1 < _length && _input[_pos + 1] == '\''))
            {
                int textStart = _textLength;
                Append(contentStart, _pos - contentStart);
                return FinishSingleQuotedScalar(start, textStart, properties);
            }

            _pos++;
            if (c == '\'')
            {
                return AddScalar(NanoYamlScalarStyle.SingleQuoted, start, _pos, textStart: -1, properties);
            }
        }

        return NoNode(NanoReadErrorKind.UnterminatedString, "Unterminated single-quoted scalar.", start);
    }

    private int FinishSingleQuotedScalar(int start, int textStart, int properties)
    {
        while (!IsEof)
        {
            char c = _input[_pos];
            if (c == '\'')
            {
                _pos++;
                if (IsEof || _input[_pos] != '\'')
                {
                    return AddScalar(NanoYamlScalarStyle.SingleQuoted, start, _pos, textStart, properties);
                }

                // Two of them are one in the text.
                Append('\'');
                _pos++;
            }
            else if (IsLineBreak(c))
            {
                TrimTrailingSpaces(textStart);
                AppendFold(ConsumeFoldedLineBreaks());
            }
            else
            {
                Append(c);
                _pos++;
            }
        }

        return NoNode(NanoReadErrorKind.UnterminatedString, "Unterminated single-quoted scalar.", start);
    }

    private int ReadDoubleQuotedScalar(int properties)
    {
        int start = _pos;
        _pos++;
        int contentStart = _pos;

        // On one line and with no escape in it, the text is a slice of the source.
        while (!IsEof)
        {
            char c = _input[_pos];
            if (c == '\\' || IsLineBreak(c))
            {
                int textStart = _textLength;
                Append(contentStart, _pos - contentStart);
                return FinishDoubleQuotedScalar(start, textStart, properties);
            }

            _pos++;
            if (c == '"')
            {
                return AddScalar(NanoYamlScalarStyle.DoubleQuoted, start, _pos, textStart: -1, properties);
            }
        }

        return NoNode(NanoReadErrorKind.UnterminatedString, "Unterminated double-quoted scalar.", start);
    }

    private int FinishDoubleQuotedScalar(int start, int textStart, int properties)
    {
        // Folding a line break removes the spaces before it, but not a space or tab that an escape wrote.
        int trimFloor = textStart;
        while (!IsEof)
        {
            char c = _input[_pos];
            if (c == '"')
            {
                _pos++;
                return AddScalar(NanoYamlScalarStyle.DoubleQuoted, start, _pos, textStart, properties);
            }

            if (c == '\\')
            {
                _pos++;
                if (IsEof)
                {
                    return NoNode(
                        NanoReadErrorKind.UnterminatedString,
                        "Unterminated escape sequence in double-quoted scalar.",
                        _pos
                    );
                }

                if (IsLineBreak(_input[_pos]))
                {
                    // An escaped line break joins the lines and keeps the spaces before it. The empty lines after
                    // it are each a line break.
                    Append('\n', ConsumeFoldedLineBreaks());
                }
                else if (!ReadEscape())
                {
                    return Failed;
                }

                trimFloor = _textLength;
            }
            else if (IsLineBreak(c))
            {
                TrimTrailingSpaces(trimFloor);
                AppendFold(ConsumeFoldedLineBreaks());
            }
            else
            {
                Append(c);
                _pos++;
            }
        }

        return NoNode(NanoReadErrorKind.UnterminatedString, "Unterminated double-quoted scalar.", start);
    }

    // A line break folds to a space, and to the empty lines after it when there are any.
    private void AppendFold(int emptyLines)
    {
        if (emptyLines == 0)
        {
            Append(' ');
        }
        else
        {
            Append('\n', emptyLines);
        }
    }

    // Reads the escape whose first character after the backslash is at pos.
    private bool ReadEscape()
    {
        int escapeStart = _pos;
        char escape = _input[_pos++];
        switch (escape)
        {
            case '0':
                Append('\0');
                return true;
            case 'a':
                Append('\a');
                return true;
            case 'b':
                Append('\b');
                return true;
            case 't':
            case '\t':
                Append('\t');
                return true;
            case 'n':
                Append('\n');
                return true;
            case 'v':
                Append('\v');
                return true;
            case 'f':
                Append('\f');
                return true;
            case 'r':
                Append('\r');
                return true;
            case 'e':
                Append('\u001B');
                return true;
            case ' ':
            case '"':
            case '/':
            case '\\':
                Append(escape);
                return true;
            case 'N':
                Append('\u0085');
                return true;
            case '_':
                Append('\u00A0');
                return true;
            case 'L':
                Append('\u2028');
                return true;
            case 'P':
                Append('\u2029');
                return true;
            case 'x':
            case 'u':
                if (!ReadHex(escape == 'x' ? 2 : 4, escapeStart, out int unit))
                {
                    return false;
                }

                Append((char)unit);
                return true;
            case 'U':
                if (!ReadHex(8, escapeStart, out int codePoint))
                {
                    return false;
                }

                if (codePoint is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF))
                {
                    return Fail(
                        NanoReadErrorKind.InvalidEscape,
                        "Invalid Unicode code point in escape sequence.",
                        escapeStart
                    );
                }

                if (codePoint < 0x10000)
                {
                    Append((char)codePoint);
                }
                else
                {
                    codePoint -= 0x10000;
                    Append((char)(0xD800 + (codePoint >> 10)));
                    Append((char)(0xDC00 + (codePoint & 0x3FF)));
                }

                return true;
            default:
                return Fail(NanoReadErrorKind.InvalidEscape, $"Unknown escape sequence '\\{escape}'.", escapeStart);
        }
    }

    private bool ReadHex(int digits, int escapeStart, out int value)
    {
        value = 0;
        for (int i = 0; i < digits; i++)
        {
            if (IsEof)
            {
                return Fail(NanoReadErrorKind.InvalidEscape, "Incomplete hex escape sequence.", escapeStart);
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
                return Fail(NanoReadErrorKind.InvalidEscape, "Invalid hex digit in escape sequence.", _pos);
            }

            value = (value << 4) | digit;
            _pos++;
        }

        return true;
    }

    // Reads a literal (|) or folded (>) scalar, whose text is the more indented lines below its header.
    private int ReadBlockScalar(int parentIndent, int properties)
    {
        int start = _pos;
        bool folded = _input[_pos] == '>';
        _pos++;

        char chomp = '\0';
        int explicitIndent = 0;
        while (!IsEof && !IsLineBreak(_input[_pos]) && _input[_pos] is not (' ' or '\t' or '#'))
        {
            char c = _input[_pos];
            if (c is '-' or '+')
            {
                if (chomp != '\0')
                {
                    return NoNode("Duplicate chomping indicator in block scalar header.", _pos);
                }

                chomp = c;
            }
            else if (c is >= '1' and <= '9')
            {
                if (explicitIndent != 0)
                {
                    return NoNode("Duplicate indentation indicator in block scalar header.", _pos);
                }

                explicitIndent = c - '0';
            }
            else
            {
                return NoNode($"Unexpected character '{c}' in block scalar header.", _pos);
            }

            _pos++;
        }

        if (!ExpectRestOfLineEmpty())
        {
            return Failed;
        }

        // The lines of the text go to the scratch buffer first, since how a line folds depends on the next one.
        int contentIndent = explicitIndent > 0 ? Math.Max(0, parentIndent) + explicitIndent : -1;
        int lineCount = 0;
        int trailingBlankLines = 0;
        int end = _pos;

        // Whether a line break follows the last line of text. The input can end without one.
        bool endsWithLineBreak = false;

        // The most spaces of an empty line before the first line of text.
        int leadingSpaces = 0;

        while (!IsEof)
        {
            int linePos = _pos;
            int lineStartSaved = _lineStart;

            int spaces = 0;
            while (!IsEof && _input[_pos] == ' ')
            {
                _pos++;
                spaces++;
            }

            if (IsEof || IsLineBreak(_input[_pos]))
            {
                // A line of only spaces is empty, unless it has more of them than the text is indented by.
                if (contentIndent >= 0 && spaces > contentIndent)
                {
                    AddBlankLines(ref lineCount, ref trailingBlankLines);
                    AddLine(ref lineCount, linePos + contentIndent, spaces - contentIndent, moreIndented: true);
                    endsWithLineBreak = !IsEof;
                }
                else
                {
                    leadingSpaces = contentIndent < 0 ? Math.Max(leadingSpaces, spaces) : leadingSpaces;
                    trailingBlankLines += IsEof ? 0 : 1;
                }

                if (!IsEof)
                {
                    AdvanceLineBreak();
                }

                end = _pos;
                continue;
            }

            // The first line that has text sets the indentation, and a line indented less ends the scalar. So does a
            // document marker, which text that is not indented could otherwise be taken to have.
            if (
                (contentIndent < 0 ? spaces <= parentIndent : spaces < contentIndent)
                || (spaces == 0 && (IsDocumentStartMarker() || IsDocumentEndMarker()))
            )
            {
                _pos = linePos;
                _lineStart = lineStartSaved;
                break;
            }

            if (contentIndent < 0)
            {
                // The text's indentation is that of its first line, which an empty line before it cannot exceed.
                if (leadingSpaces > spaces)
                {
                    return NoNode(
                        "An empty line before a block scalar's text is indented more than the text.",
                        linePos
                    );
                }

                contentIndent = spaces;
            }

            AddBlankLines(ref lineCount, ref trailingBlankLines);

            int extraSpaces = spaces - contentIndent;
            bool moreIndented = extraSpaces > 0 || _input[_pos] == '\t';
            int textStartOfLine = _pos - extraSpaces;
            while (!IsEof && !IsLineBreak(_input[_pos]))
            {
                _pos++;
            }

            AddLine(ref lineCount, textStartOfLine, _pos - textStartOfLine, moreIndented);
            end = _pos;
            endsWithLineBreak = !IsEof;

            if (!IsEof)
            {
                AdvanceLineBreak();
            }
        }

        int textStart = _textLength;
        if (lineCount == 0)
        {
            if (chomp == '+')
            {
                Append('\n', trailingBlankLines);
            }
        }
        else
        {
            AppendBlockScalarLines(lineCount, folded);
            if (chomp != '-' && endsWithLineBreak)
            {
                Append('\n');
            }

            if (chomp == '+')
            {
                Append('\n', trailingBlankLines);
            }
        }

        return AddScalar(
            folded ? NanoYamlScalarStyle.Folded : NanoYamlScalarStyle.Literal,
            start,
            end,
            textStart,
            properties
        );
    }

    private void AddBlankLines(ref int lineCount, ref int blankLines)
    {
        for (; blankLines > 0; blankLines--)
        {
            AddLine(ref lineCount, 0, 0, moreIndented: false);
        }
    }

    // A line of a block scalar: where its text starts, how long it is, and whether it is indented more than the rest.
    private void AddLine(ref int lineCount, int start, int length, bool moreIndented)
    {
        NanoBuffers.EnsureCapacity(ref _scratch, lineCount * 3, (lineCount + 1) * 3);
        int[] lines = _scratch ?? throw new InvalidOperationException("The scratch buffer was not rented.");
        lines[lineCount * 3] = start;
        lines[(lineCount * 3) + 1] = length;
        lines[(lineCount * 3) + 2] = moreIndented ? 1 : 0;
        lineCount++;
    }

    private void AppendBlockScalarLines(int lineCount, bool folded)
    {
        int[] lines = _scratch ?? throw new InvalidOperationException("The scratch buffer was not rented.");
        if (!folded)
        {
            for (int i = 0; i < lineCount; i++)
            {
                if (i > 0)
                {
                    Append('\n');
                }

                Append(lines[i * 3], lines[(i * 3) + 1]);
            }

            return;
        }

        // YAML 1.2.2 §8.1.3: the line break after an ordinary line folds to a space when another ordinary line
        // follows directly, and folds away when empty lines separate them, leaving each empty line as a line break.
        // The breaks around a more indented line, which includes one that starts with a tab, are kept.
        int emptyLines = 0;
        bool seenContent = false;
        bool previousMoreIndented = false;
        for (int i = 0; i < lineCount; i++)
        {
            int length = lines[(i * 3) + 1];
            bool moreIndented = lines[(i * 3) + 2] != 0;
            if (length == 0)
            {
                emptyLines++;
                continue;
            }

            if (!seenContent)
            {
                Append('\n', emptyLines);
            }
            else if (previousMoreIndented || moreIndented)
            {
                Append('\n', emptyLines + 1);
            }
            else
            {
                AppendFold(emptyLines);
            }

            Append(lines[i * 3], length);
            emptyLines = 0;
            seenContent = true;
            previousMoreIndented = moreIndented;
        }
    }

    // Reads the anchor and tag at pos, in either order. A node that has some already keeps them, and gets a problem
    // for a second anchor or tag.
    private bool ReadNodeProperties(ref int properties)
    {
        int anchorStart = -1;
        int anchorEnd = -1;
        int tagStart = -1;
        int tagEnd = -1;
        if (properties >= 0 && _properties is { } existing)
        {
            anchorStart = existing[properties];
            anchorEnd = existing[properties + 1];
            tagStart = existing[properties + 2];
            tagEnd = existing[properties + 3];
        }

        while (!IsEof && _input[_pos] is '&' or '!')
        {
            int start = _pos;
            _pos++;
            if (_input[start] == '&')
            {
                if (anchorStart >= 0)
                {
                    return Fail("A node cannot have more than one anchor.", start);
                }

                while (!IsEof && IsAnchorChar(_input[_pos]))
                {
                    _pos++;
                }

                if (_pos == start + 1)
                {
                    return Fail("Anchor name cannot be empty.", start);
                }

                anchorStart = start + 1;
                anchorEnd = _pos;
            }
            else
            {
                if (tagStart >= 0)
                {
                    return Fail("A node cannot have more than one tag.", start);
                }

                if (!IsEof && _input[_pos] == '<')
                {
                    while (!IsEof && _input[_pos] != '>' && !IsLineBreak(_input[_pos]))
                    {
                        _pos++;
                    }

                    if (IsEof || _input[_pos] != '>')
                    {
                        return Fail("Unterminated verbatim tag.", _pos);
                    }

                    _pos++;
                }
                else
                {
                    while (!IsEof && IsAnchorChar(_input[_pos]))
                    {
                        _pos++;
                    }
                }

                tagStart = start;
                tagEnd = _pos;
            }

            SkipSpacesAndTabs();
        }

        if (anchorStart < 0 && tagStart < 0)
        {
            properties = -1;
            return true;
        }

        NanoBuffers.EnsureCapacity(ref _properties, _propertyCount, _propertyCount + PropertySize);
        int[] buffer = _properties ?? throw new InvalidOperationException("The properties buffer was not rented.");
        buffer[_propertyCount] = anchorStart;
        buffer[_propertyCount + 1] = anchorEnd;
        buffer[_propertyCount + 2] = tagStart;
        buffer[_propertyCount + 3] = tagEnd;
        properties = _propertyCount;
        _propertyCount += PropertySize;
        return true;
    }

    private int ReadAlias()
    {
        int start = _pos;
        _pos++;
        while (!IsEof && IsAnchorChar(_input[_pos]))
        {
            _pos++;
        }

        return _pos == start + 1
            ? NoNode("Alias name cannot be empty.", start)
            : AddNode(NanoYamlType.Alias, NanoYamlScalarStyle.Plain, start, _pos, properties: -1);
    }
}
