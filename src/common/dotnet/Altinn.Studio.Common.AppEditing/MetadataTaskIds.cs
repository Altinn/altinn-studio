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
                    cursor = MetadataPropertyRemoval.Append(result, text, cursor, property);
                    break;

                default:
                    throw new ArgumentException("The edit does not match the declaration.", nameof(edits));
            }
        }
        return result.Append(text, cursor, text.Length - cursor).ToString();
    }
}
