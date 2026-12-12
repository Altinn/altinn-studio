using Altinn.Studio.Common.AppEditing;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppUpgrade.v8Tov9;

/// <summary>Task and PDF plans must agree about the bindings that can safely move from v8 to v9.</summary>
internal static class TaskBindingPolicy
{
    internal sealed record Decision(int Index, string Code, TaskIdEdit Edit = TaskIdEdit.Keep);

    // PDF generation also depends on the task binding. An unresolved scalar must not be
    // silently retired by transforming a different property on the same data type.
    internal static IEnumerable<int> UnresolvedIndices(MetadataBindings document) =>
        Decide(document).Where(action => action.Edit == TaskIdEdit.Keep).Select(action => action.Index);

    internal static List<Decision> Decide(MetadataBindings document)
    {
        var actions = new List<Decision>();
        var declarations = new DataTypeDeclarations(document);
        for (var i = 0; i < document.DataTypes.Count; i++)
        {
            var binding = document.DataTypes[i];
            if (binding.TaskId is { } property)
                actions.Add(Decide(i, binding, property, declarations));
        }
        return actions;
    }

    private static Decision Decide(
        int index,
        DataTypeBinding binding,
        TaskIdDeclaration property,
        DataTypeDeclarations declarations
    )
    {
        if (string.IsNullOrEmpty(binding.Id) || binding.HasDuplicateId || declarations.IsDuplicate(binding.Id))
            return new(index, "metadata.ambiguousDataType");
        if (binding.TaskIdDeclarations.Count > 1 || binding.HasDuplicateTaskIds)
            return new(index, "metadata.duplicateBinding");
        if (property.Kind == TaskIdKind.Invalid)
            return new(index, "metadata.invalidTaskId");
        if (binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array))
            return new(index, "metadata.invalidTaskIds");
        if (property.Value is not { Length: > 0 } task)
            return new(index, "metadata.emptyTaskId", TaskIdEdit.Remove);
        if (binding.TaskIdsKind == TaskIdsKind.Missing)
            return new(index, "metadata.convertTaskId", TaskIdEdit.ReplaceWithList);

        // Neither declaration establishes which binding the author intended. Keep both until
        // they agree so that a second run can still explain the difference.
        return binding.ListedTasks.Contains(task, StringComparer.Ordinal)
            ? new(index, "metadata.redundantTaskId", TaskIdEdit.Remove)
            : new(index, "metadata.conflictingBinding");
    }

    // Merely silencing ALTINNAPP0603 would also succeed if an edit deleted the entire data type.
    internal static bool PreservesBindings(
        MetadataBindings source,
        MetadataBindings? candidate,
        TaskIdEdit[]? edits = null
    )
    {
        if (
            candidate is null
            || candidate.HasDuplicateDataTypes
            || candidate.HasInvalidDataTypes
            || candidate.HasDataTypes != source.HasDataTypes
            || candidate.DataTypes.Count != source.DataTypes.Count
        )
            return false;

        for (var i = 0; i < source.DataTypes.Count; i++)
        {
            var before = source.DataTypes[i];
            var after = candidate.DataTypes[i];
            if (
                before.Id != after.Id
                || before.BoundTasks != after.BoundTasks
                || before.HasDuplicateId != after.HasDuplicateId
            )
                return false;
            if (edits is null || edits[i] == TaskIdEdit.Keep)
            {
                if (!SameDeclarations(before, after))
                    return false;
            }
            else if (
                after.TaskId is not null
                || after.HasDuplicateTaskIds
                || after.TaskIdsKind is not (TaskIdsKind.Array or TaskIdsKind.Missing)
            )
                return false;
        }
        return true;
    }

    // The effective list can stay the same when a conflicting legacy declaration disappears.
    // That would lose the author's input and prevent a later run from explaining the conflict.
    private static bool SameDeclarations(DataTypeBinding before, DataTypeBinding after)
    {
        var original = before.TaskIdDeclarations;
        var revised = after.TaskIdDeclarations;
        if (
            before.TaskIdsKind != after.TaskIdsKind
            || before.HasDuplicateTaskIds != after.HasDuplicateTaskIds
            || original.Count != revised.Count
        )
            return false;
        for (var i = 0; i < original.Count; i++)
            if (original[i].Kind != revised[i].Kind || original[i].Value != revised[i].Value)
                return false;
        return true;
    }
}
