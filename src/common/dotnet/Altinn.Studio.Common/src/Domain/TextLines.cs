using System;
using System.Buffers;

namespace Altinn.Studio.Common.Domain;

// The place of any index in a text, with the line and column a reader's error gives for the same index. It reads the
// text once, so the places of many indexes cost no more than the place of one, into an array from the shared pool,
// which Dispose gives back.
internal struct TextLines : IDisposable
{
    private readonly string _text;
    private int[]? _starts;
    private readonly int _count;

    public TextLines(string text)
    {
        _text = text;
        int[] starts = ArrayPool<int>.Shared.Rent(64);
        // A byte order mark is not part of the first line.
        int at = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
        starts[0] = at;
        int count = 1;
        ReadOnlySpan<char> rest = text.AsSpan(at);
        while (rest.IndexOfAny('\r', '\n') is >= 0 and var lineBreak)
        {
            bool both = rest[lineBreak] == '\r' && lineBreak + 1 < rest.Length && rest[lineBreak + 1] == '\n';
            int next = lineBreak + (both ? 2 : 1);
            at += next;
            rest = rest.Slice(next);
            if (count == starts.Length)
            {
                int[] grown = ArrayPool<int>.Shared.Rent(count * 2);
                Array.Copy(starts, grown, count);
                ArrayPool<int>.Shared.Return(starts);
                starts = grown;
            }

            starts[count++] = at;
        }

        _starts = starts;
        _count = count;
    }

    // False for the default value, which has read no text.
    public readonly bool HasText => _starts is not null;

    public readonly TextRange Range(int start, int end) => new(Position(start), Position(end));

    public readonly TextPosition Position(int index)
    {
        int[] starts = _starts ?? throw new InvalidOperationException("The lines have read no text.");
        index = Math.Max(starts[0], Math.Min(index, _text.Length));
        // The line feed of a carriage return and line feed is where the next line starts.
        if (index > 0 && index < _text.Length && _text[index] == '\n' && _text[index - 1] == '\r')
        {
            index++;
        }

        int found = Array.BinarySearch(starts, 0, _count, index);
        int line = found >= 0 ? found : ~found - 1;
        return new TextPosition(line + 1, index - starts[line] + 1);
    }

    public void Dispose()
    {
        if (_starts is { } starts)
        {
            _starts = null;
            ArrayPool<int>.Shared.Return(starts);
        }
    }
}
