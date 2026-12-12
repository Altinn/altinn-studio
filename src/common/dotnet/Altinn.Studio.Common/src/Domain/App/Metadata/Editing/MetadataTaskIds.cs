using System;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>A change to one data type's legacy <c>taskId</c> declaration.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum TaskIdEdit
{
    /// <summary>Leave the data type exactly as written.</summary>
    Keep,

    /// <summary>Rename the property and wrap its nonempty string value in an array.</summary>
    ReplaceWithList,

    /// <summary>Remove an empty scalar or one already present in the explicit task list.</summary>
    Remove,
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class DataTypeBinding
{
    /// <summary>
    /// How this declaration can be rewritten without losing a task. An explicit list takes precedence,
    /// but a conflicting scalar may be the only record of the author's intent. Leave both for review.
    /// </summary>
    public TaskIdEdit SafeTaskIdEdit
    {
        get
        {
            if (
                TaskIdDeclarations.Count != 1
                || TaskId is not { } property
                || property.Kind == TaskIdKind.Invalid
                || HasDuplicateTaskIds
                || TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
            )
            {
                return TaskIdEdit.Keep;
            }
            if (property.Value is not { Length: > 0 } task)
            {
                return TaskIdEdit.Remove;
            }
            if (TaskIdsKind == TaskIdsKind.Missing)
            {
                return TaskIdEdit.ReplaceWithList;
            }

            for (int i = 0; i < ListedTasks.Count; i++)
            {
                if (ListedTasks[i] == task)
                {
                    return TaskIdEdit.Remove;
                }
            }
            return TaskIdEdit.Keep;
        }
    }
}

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class MetadataBindings
{
    /// <summary>
    /// Applies one instruction per data type in document order, including entries without IDs.
    /// Returns the original text when all instructions are <see cref="TaskIdEdit.Keep"/>.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The instructions do not match the parsed array or would discard a task declaration.
    /// </exception>
    public string ApplyTaskIdEdits(ReadOnlySpan<TaskIdEdit> edits)
    {
        if (HasInvalidDataTypes || HasDuplicateDataTypes || edits.Length != DataTypes.Count)
        {
            throw new ArgumentException(
                "Expected one instruction per data type in an unambiguous array.",
                nameof(edits)
            );
        }

        var writer = new MetadataWriter(Source);
        for (int i = 0; i < edits.Length; i++)
        {
            var edit = edits[i];
            if (edit == TaskIdEdit.Keep)
            {
                continue;
            }

            var binding = DataTypes[i];
            if (binding.TaskId is not { } property || edit != binding.SafeTaskIdEdit)
            {
                throw new ArgumentException(
                    $"The edit does not preserve the binding at dataTypes[{i}].",
                    nameof(edits)
                );
            }

            if (edit == TaskIdEdit.Remove)
            {
                writer.Remove(property);
            }
            else
            {
                writer.ReplaceWithList(property);
            }
        }
        return writer.Finish();
    }
}
