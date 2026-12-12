using System;
using System.Linq;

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
sealed partial class FormsMetadata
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
            if (binding.TaskId is not { } property || !CanApply(binding, property, edit))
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

    // The caller selects the operation. The writer only accepts a single, well-formed value and
    // cannot remove its text unless that text is empty or already present in the surviving list.
    private static bool CanApply(DataTypeDeclaration binding, TaskIdDeclaration property, TaskIdEdit edit)
    {
        if (
            binding.TaskIdDeclarations.Count != 1
            || property.Kind == TaskIdKind.Invalid
            || binding.HasDuplicateTaskIds
            || binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
        )
        {
            return false;
        }
        return edit switch
        {
            TaskIdEdit.ReplaceWithList => binding.TaskIdsKind == TaskIdsKind.Missing
                && property.Value is { Length: > 0 },
            TaskIdEdit.Remove => string.IsNullOrEmpty(property.Value) || binding.ListedTasks.Contains(property.Value),
            _ => false,
        };
    }
}
