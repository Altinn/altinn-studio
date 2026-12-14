using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain;

// The place of any index in a text, with the line and column a reader's error gives for the same index. It reads the
// text once, so the places of many indexes cost no more than the place of one.
internal sealed class TextLines
{
    private readonly string _text;
    private readonly int[] _starts;

    public TextLines(string text)
    {
        _text = text;
        // A byte order mark is not part of the first line.
        var starts = new List<int> { text.Length > 0 && text[0] == '﻿' ? 1 : 0 };
        for (int i = starts[0]; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            if (c is '\r' or '\n')
            {
                starts.Add(i + 1);
            }
        }

        _starts = [.. starts];
    }

    public TextRange Range(int start, int end) => new(Position(start), Position(end));

    public TextPosition Position(int index)
    {
        index = Math.Max(_starts[0], Math.Min(index, _text.Length));
        // The line feed of a carriage return and line feed is where the next line starts.
        if (index > 0 && index < _text.Length && _text[index] == '\n' && _text[index - 1] == '\r')
        {
            index++;
        }

        int found = Array.BinarySearch(_starts, index);
        int line = found >= 0 ? found : ~found - 1;
        return new TextPosition(line + 1, index - _starts[line] + 1);
    }
}
