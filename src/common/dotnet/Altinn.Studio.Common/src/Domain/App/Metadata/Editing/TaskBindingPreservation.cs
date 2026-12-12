using System;

namespace Altinn.Studio.Common.Domain.App;

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class MetadataBindings
{
    /// <summary>
    /// Checks an unrelated change. Every data type must keep its task declarations, including conflicts.
    /// </summary>
    public bool PreservesTaskBindings(MetadataBindings? candidate) => CheckBindings(candidate, default);

    /// <summary>
    /// Checks the result of <see cref="ApplyTaskIdEdits"/>, including any subsequent changes. Removing
    /// a diagnostic alone would also succeed if a whole data type or a conflicting scalar disappeared.
    /// </summary>
    public bool PreservesTaskBindings(MetadataBindings? candidate, ReadOnlySpan<TaskIdEdit> edits) =>
        edits.Length == DataTypes.Count && CheckBindings(candidate, edits);

    private bool CheckBindings(MetadataBindings? candidate, ReadOnlySpan<TaskIdEdit> edits)
    {
        if (
            HasInvalidDataTypes
            || HasDuplicateDataTypes
            || candidate is null
            || candidate.HasDuplicateDataTypes
            || candidate.HasInvalidDataTypes
            || candidate.HasDataTypes != HasDataTypes
            || candidate.DataTypes.Count != DataTypes.Count
        )
        {
            return false;
        }

        for (int i = 0; i < DataTypes.Count; i++)
        {
            var before = DataTypes[i];
            var after = candidate.DataTypes[i];
            if (
                before.Id != after.Id
                || before.IsObject != after.IsObject
                || before.HasInvalidId != after.HasInvalidId
                || before.HasDuplicateId != after.HasDuplicateId
                || before.BoundTasks != after.BoundTasks
            )
            {
                return false;
            }

            var edit = edits.IsEmpty ? TaskIdEdit.Keep : edits[i];
            if (edit == TaskIdEdit.Keep)
            {
                if (!SameDeclarations(before, candidate.Source, after))
                {
                    return false;
                }
            }
            else if (
                edit != before.SafeTaskIdEdit
                || after.TaskId is not null
                || after.HasDuplicateTaskIds
                || after.TaskIdsKind != (edit == TaskIdEdit.ReplaceWithList ? TaskIdsKind.Array : before.TaskIdsKind)
            )
            {
                return false;
            }
        }
        return true;
    }

    private bool SameDeclarations(DataTypeBinding before, string revised, DataTypeBinding after)
    {
        var original = before.TaskIdDeclarations;
        var updated = after.TaskIdDeclarations;
        if (
            before.TaskIdsKind != after.TaskIdsKind
            || before.HasDuplicateTaskIds != after.HasDuplicateTaskIds
            || original.Count != updated.Count
            || before.UnresolvedTaskLists.Count != after.UnresolvedTaskLists.Count
        )
        {
            return false;
        }
        // Compare each property in its own declaration order. A malformed taskId and a shadowed
        // taskIds list can hold identical JSON tokens, but they cannot substitute for each other.
        for (int i = 0; i < original.Count; i++)
        {
            var left = original[i];
            var right = updated[i];
            if (left.Kind != right.Kind || left.Value != right.Value)
            {
                return false;
            }
            if (
                left.Kind == TaskIdKind.Invalid
                && !SameToken((left.ValueStart, left.End), (right.ValueStart, right.End))
            )
            {
                return false;
            }
        }
        for (int i = 0; i < before.UnresolvedTaskLists.Count; i++)
        {
            if (!SameToken(before.UnresolvedTaskLists[i], after.UnresolvedTaskLists[i]))
            {
                return false;
            }
        }
        return true;

        bool SameToken((int Start, int End) left, (int Start, int End) right) =>
            Source
                .AsSpan(left.Start, left.End - left.Start)
                .SequenceEqual(revised.AsSpan(right.Start, right.End - right.Start));
    }
}
