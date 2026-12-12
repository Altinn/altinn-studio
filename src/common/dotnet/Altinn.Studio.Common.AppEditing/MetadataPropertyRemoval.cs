using System;
using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppEditing;

internal static class MetadataPropertyRemoval
{
    // Prefer removing the following comma. For the last member, remove the one before it.
    // Keep comments even when they split the property itself or contain punctuation.
    internal static int Append(StringBuilder result, string text, int cursor, MetadataProperty property)
    {
        var start = property.Start;
        var end = property.End;
        var next = SkipTrivia(text, end);
        var hasNextComma = text[next] == ',';
        if (!hasNextComma)
        {
            var previous = SkipTrivia(text, property.PreviousEnd);
            if (previous < start && text[previous] == ',')
            {
                result.Append(text, cursor, previous - cursor);
                cursor = previous + 1;
            }
        }

        var commentInside = text.AsSpan(property.NameEnd, property.ValueStart - property.NameEnd).Contains('/');
        var commentBeforeComma = hasNextComma && text.AsSpan(end, next - end).Contains('/');
        if (commentInside || commentBeforeComma)
        {
            result.Append(text, cursor, start - cursor);
            var colon = SkipTrivia(text, property.NameEnd);
            result.Append(text, property.NameEnd, colon - property.NameEnd);
            result.Append(text, colon + 1, property.ValueStart - colon - 1);
            if (!hasNextComma)
                return end;
            result.Append(text, end, next - end);
            return next + 1;
        }

        if (hasNextComma)
            end = next + 1;
        while (text[end] is ' ' or '\t')
            end++;
        if (text[end] is '\r' or '\n')
        {
            while (start > cursor && text[start - 1] is ' ' or '\t')
                start--;
            // A declaration alone on its line takes its indentation and line break with it.
            if (start > 0 && text[start - 1] is '\r' or '\n')
            {
                if (text[end] == '\r')
                    end++;
                if (text[end] == '\n')
                    end++;
            }
        }
        result.Append(text, cursor, start - cursor);
        return end;
    }

    // The reader has already validated this input. Trivia between members always ends at
    // another token (possibly the closing brace), never at the end of the document.
    private static int SkipTrivia(string text, int offset)
    {
        while (true)
        {
            switch (text[offset])
            {
                case ' ' or '\t' or '\r' or '\n':
                    offset++;
                    break;
                case '/' when text[offset + 1] == '/':
                    offset += 2;
                    while (text[offset] is not ('\r' or '\n'))
                        offset++;
                    break;
                case '/':
                    offset = text.IndexOf("*/", offset + 2, StringComparison.Ordinal) + 2;
                    break;
                default:
                    return offset;
            }
        }
    }
}
