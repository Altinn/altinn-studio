using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Span replacements on a plain text document that leave everything else as written. The changes are collected and
/// applied together against the text the spans were located in.
/// </summary>
internal sealed class TextSourceEdit
{
    private readonly string _text;
    private readonly List<Splice> _splices = [];

    /// <summary>Starts changes to the text that the spans to change were read from.</summary>
    public TextSourceEdit(string text)
    {
        SerializationCompat.ThrowIfNull(text, nameof(text));
        _text = text;
    }

    /// <summary>Whether no change has been asked for.</summary>
    public bool IsEmpty => _splices.Count == 0;

    /// <summary>Replaces the characters in <c>[start, end)</c> with <paramref name="replacement"/>.</summary>
    public void Replace(int start, int end, string replacement)
    {
        SerializationCompat.ThrowIfNull(replacement, nameof(replacement));
        if (start < 0 || end < start || end > _text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "The span is outside the text.");
        }

        if (
            end - start == replacement.Length
            && string.CompareOrdinal(_text, start, replacement, 0, replacement.Length) == 0
        )
        {
            return;
        }

        _splices.Add(new Splice(start, end, replacement));
    }

    /// <summary>The text with the changes made. The same text when there are none.</summary>
    /// <exception cref="InvalidOperationException">Two changes touch the same place.</exception>
    public string Apply()
    {
        if (IsEmpty)
        {
            return _text;
        }

        var ordered = new List<(Splice Splice, int Order)>(_splices.Count);
        for (int i = 0; i < _splices.Count; i++)
        {
            ordered.Add((_splices[i], i));
        }

        ordered.Sort(
            static (left, right) =>
                left.Splice.Start != right.Splice.Start
                    ? left.Splice.Start.CompareTo(right.Splice.Start)
                    : left.Order.CompareTo(right.Order)
        );

        var result = new StringBuilder(_text.Length + 64);
        int cursor = 0;
        foreach ((Splice splice, _) in ordered)
        {
            if (splice.Start < cursor)
            {
                throw new InvalidOperationException("Two changes touch the same place in the text.");
            }

            result.Append(_text, cursor, splice.Start - cursor).Append(splice.Text);
            cursor = splice.End;
        }

        return result.Append(_text, cursor, _text.Length - cursor).ToString();
    }

    private readonly struct Splice
    {
        public Splice(int start, int end, string text)
        {
            Start = start;
            End = end;
            Text = text;
        }

        public int Start { get; }
        public int End { get; }
        public string Text { get; }
    }
}
