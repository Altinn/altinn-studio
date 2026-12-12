using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Task and PDF plans must agree about the bindings that can safely move from v8 to v9.</summary>
internal static class TaskBindingPolicy
{
    internal readonly record struct Decision(int Index, string Code, TaskIdEdit Edit = TaskIdEdit.Keep);

    internal static List<Decision> Decide(FormsMetadata document)
    {
        var actions = new List<Decision>();
        for (var i = 0; i < document.DataTypes.Count; i++)
        {
            if (Decide(i, document.DataTypes[i]) is { } action)
                actions.Add(action);
        }
        return actions;
    }

    private static Decision? Decide(int index, DataTypeDeclaration binding)
    {
        if (binding.TaskId is null)
            return null;
        // Two array entries with the same ID keep their own bindings. Two ID properties on one entry
        // are ambiguous even if the app can read the last one.
        if (string.IsNullOrEmpty(binding.Id) || binding.HasDuplicateId)
            return new(index, "metadata.ambiguousDataType");
        if (binding.TaskIdDeclarations.Count > 1 || binding.HasDuplicateTaskIds)
            return new(index, "metadata.duplicateBinding");

        var source = new V8TaskBinding(binding);
        if (!source.IsReadable)
            return new(index, "metadata.invalidTaskId");
        if (binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array))
            return new(index, "metadata.invalidTaskIds");
        if (source.TaskId is null)
            return new(index, "metadata.emptyTaskId", TaskIdEdit.Remove);
        if (binding.TaskIdsKind == TaskIdsKind.Missing)
            return new(index, "metadata.convertTaskId", TaskIdEdit.ReplaceWithList);
        return new V9TaskBinding(binding).IsBoundTo(source.TaskId)
            ? new(index, "metadata.redundantTaskId", TaskIdEdit.Remove)
            : new(index, "metadata.conflictingBinding");
    }

    // The PDF migration can run before conversion, after it, or on a partially upgraded app. It must
    // never erase a flag when the two versions disagree about which task needs the PDF.
    internal static ValueList<string>? TasksForPdf(int index, DataTypeDeclaration binding)
    {
        if (
            binding.HasDuplicateTaskIds
            || binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
            || Decide(index, binding) is { Edit: TaskIdEdit.Keep }
        )
            return null;

        return TargetTasks(binding);
    }

    private static ValueList<string> TargetTasks(DataTypeDeclaration binding) =>
        binding.TaskIdsKind == TaskIdsKind.Missing && new V8TaskBinding(binding).TaskId is { } task
            ? [task]
            : new V9TaskBinding(binding).TaskIds;

    // A diagnostic can disappear because a model was deleted or a conflicting declaration was lost.
    // Check the full set of entries and prove the selected transition at each position.
    internal static bool Preserves(FormsMetadata source, FormsMetadata? candidate, ReadOnlySpan<TaskIdEdit> edits)
    {
        if (candidate is null || edits.Length != source.DataTypes.Count || !source.HasSameDataTypeEntries(candidate))
            return false;

        for (var i = 0; i < edits.Length; i++)
        {
            if (edits[i] == TaskIdEdit.Keep)
            {
                if (!source.HasSameTaskDeclarations(candidate, i))
                    return false;
                continue;
            }

            var before = source.DataTypes[i];
            var after = candidate.DataTypes[i];
            var expectedKind = edits[i] == TaskIdEdit.ReplaceWithList ? TaskIdsKind.Array : before.TaskIdsKind;
            if (
                Decide(i, before)?.Edit != edits[i]
                || after.TaskId is not null
                || after.HasDuplicateTaskIds
                || after.TaskIdsKind != expectedKind
                || new V9TaskBinding(after).TaskIds != TargetTasks(before)
            )
                return false;
        }
        return true;
    }
}
