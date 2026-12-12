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
    public bool PreservesTaskBindings(MetadataBindings? candidate)
    {
        if (candidate is null || !HasSameDataTypeEntries(candidate))
        {
            return false;
        }
        for (int i = 0; i < DataTypes.Count; i++)
        {
            if (!HasSameTaskDeclarations(candidate, i))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Whether both documents have unambiguous arrays with the same data type identities in file order.
    /// Two entries can have the same ID and still have separate task assignments.
    /// </summary>
    public bool HasSameDataTypeEntries(MetadataBindings candidate)
    {
        if (
            HasInvalidDataTypes
            || HasDuplicateDataTypes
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
                || !SameTokens(before.UnresolvedIds, candidate.Source, after.UnresolvedIds)
            )
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Compares both task properties at one position, including invalid and repeated declarations.</summary>
    public bool HasSameTaskDeclarations(MetadataBindings candidate, int index)
    {
        var before = DataTypes[index];
        var after = candidate.DataTypes[index];
        var original = before.TaskIdDeclarations;
        var updated = after.TaskIdDeclarations;
        if (
            before.TaskIdsKind != after.TaskIdsKind
            || before.ListedTasks != after.ListedTasks
            || before.HasDuplicateTaskIds != after.HasDuplicateTaskIds
            || original.Count != updated.Count
            || !SameTokens(before.UnresolvedTaskLists, candidate.Source, after.UnresolvedTaskLists)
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
                && !SameToken((left.ValueStart, left.End), candidate.Source, (right.ValueStart, right.End))
            )
            {
                return false;
            }
        }
        return true;
    }

    private bool SameTokens(ValueList<(int Start, int End)> left, string revised, ValueList<(int Start, int End)> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        for (int i = 0; i < left.Count; i++)
        {
            if (!SameToken(left[i], revised, right[i]))
            {
                return false;
            }
        }
        return true;
    }

    private bool SameToken((int Start, int End) left, string revised, (int Start, int End) right) =>
        Source
            .AsSpan(left.Start, left.End - left.Start)
            .SequenceEqual(revised.AsSpan(right.Start, right.End - right.Start));
}
