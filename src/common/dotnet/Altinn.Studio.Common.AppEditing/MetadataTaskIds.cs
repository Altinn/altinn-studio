using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppEditing;

/// <summary>The requested change to one data type's legacy taskId declaration.</summary>
public enum TaskIdEdit
{
    /// <summary>Leave the data type exactly as written.</summary>
    Keep,

    /// <summary>Rename the property and wrap its string value in an array.</summary>
    ReplaceWithList,

    /// <summary>Remove the scalar property, leaving any existing taskIds alone.</summary>
    Remove,
}

/// <summary>
/// Edits the text that produced the binding facts. An edit addresses an array position, so even an
/// unrelated data type without an ID keeps its place. The caller decides which bindings to change.
/// </summary>
public static class MetadataTaskIds
{
    /// <summary>
    /// Returns the revised document. Each data type needs one instruction in document order.
    /// The caller must resolve ambiguous declarations before requesting an edit to them.
    /// </summary>
    public static string Apply(MetadataBindings document, IReadOnlyList<TaskIdEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count != document.DataTypes.Count || document.HasDuplicateDataTypes)
            throw new ArgumentException("Expected one instruction per unambiguous data type.", nameof(edits));

        var text = document.Source;
        var result = new StringBuilder(text.Length);
        var cursor = 0;
        for (var i = 0; i < edits.Count; i++)
        {
            if (edits[i] == TaskIdEdit.Keep)
                continue;

            var dataType = document.DataTypes[i];
            if (dataType.TaskIdDeclarations is not [var property])
                throw new ArgumentException("Expected a single taskId declaration.", nameof(edits));

            switch (edits[i])
            {
                case TaskIdEdit.ReplaceWithList
                    when property.Kind == TaskIdKind.String && dataType.TaskIdsKind == TaskIdsKind.Missing:
                    result.Append(text, cursor, property.Start - cursor);
                    result.Append("\"taskIds\"");
                    result.Append(text, property.NameEnd, property.ValueStart - property.NameEnd);
                    result
                        .Append('[')
                        .Append(text, property.ValueStart, property.End - property.ValueStart)
                        .Append(']');
                    cursor = property.End;
                    break;

                case TaskIdEdit.Remove when property.Kind is TaskIdKind.String or TaskIdKind.Null:
                    cursor = Remove(result, text, cursor, property);
                    break;

                default:
                    throw new ArgumentException("The edit does not match the declaration.", nameof(edits));
            }
        }
        return result.Append(text, cursor, text.Length - cursor).ToString();
    }

    // Prefer removing the following comma. For the last member, remove the one before it.
    // Keep comments even when they split the property itself or contain punctuation.
    private static int Remove(StringBuilder result, string text, int cursor, TaskIdDeclaration property)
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
