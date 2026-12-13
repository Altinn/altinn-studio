using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Task and PDF plans must agree about the bindings that can safely move from v8 to v9.</summary>
internal static class TaskBindingPolicy
{
    internal static TaskBindingDecision? Decide(DataTypeDeclaration binding)
    {
        if (binding.TaskId is null)
            return null;
        // Two array entries with the same ID keep their own bindings. Two ID properties on one entry
        // are ambiguous even if the app can read the last one.
        if (string.IsNullOrEmpty(binding.Id) || binding.HasDuplicateId)
            return new TaskBindingDecision.AmbiguousDataType();
        if (binding.TaskIdDeclarations.Count > 1 || binding.HasDuplicateTaskIds)
            return new TaskBindingDecision.DuplicateBinding();

        var source = new V8TaskBinding(binding);
        if (!source.IsReadable)
            return new TaskBindingDecision.InvalidTaskId();
        if (binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array))
            return new TaskBindingDecision.InvalidTaskIds();
        if (source.TaskId is null)
            return new TaskBindingDecision.EmptyTaskId();
        if (binding.TaskIdsKind == TaskIdsKind.Missing)
            return new TaskBindingDecision.ConvertTaskId();
        return new V9TaskBinding(binding).IsBoundTo(source.TaskId)
            ? new TaskBindingDecision.RedundantTaskId()
            : new TaskBindingDecision.ConflictingBinding();
    }

    // The PDF migration can run before conversion, after it, or on a partially upgraded app. It must
    // never erase a flag when the two versions disagree about which task needs the PDF.
    internal static ValueList<string>? TasksForPdf(DataTypeDeclaration binding)
    {
        if (
            binding.HasDuplicateTaskIds
            || binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
            || Decide(binding) is { Edit: TaskIdEdit.Keep }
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
                Decide(before)?.Edit != edits[i]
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

/// <summary>A decision determines both the permitted edit and its stable reporting code.</summary>
internal abstract record TaskBindingDecision : UpgradeDetail
{
    private TaskBindingDecision(string code, TaskIdEdit edit = TaskIdEdit.Keep) => (Code, Edit) = (code, edit);

    private string Code { get; }
    internal TaskIdEdit Edit { get; }

    internal sealed record ConvertTaskId() : TaskBindingDecision("metadata.convertTaskId", TaskIdEdit.ReplaceWithList);

    internal sealed record EmptyTaskId() : TaskBindingDecision("metadata.emptyTaskId", TaskIdEdit.Remove);

    internal sealed record RedundantTaskId() : TaskBindingDecision("metadata.redundantTaskId", TaskIdEdit.Remove);

    internal sealed record InvalidTaskId() : TaskBindingDecision("metadata.invalidTaskId");

    internal sealed record InvalidTaskIds() : TaskBindingDecision("metadata.invalidTaskIds");

    internal sealed record ConflictingBinding() : TaskBindingDecision("metadata.conflictingBinding");

    internal sealed record DuplicateBinding() : TaskBindingDecision("metadata.duplicateBinding");

    internal sealed record AmbiguousDataType() : TaskBindingDecision("metadata.ambiguousDataType");

    internal UpgradeFinding Report(IReadOnlyList<UpgradeEvidence> sites, bool canEdit)
    {
        var manual = Edit == TaskIdEdit.Keep;
        var automatic = canEdit ? UpgradeDisposition.Verified : UpgradeDisposition.Blocked;
        return UpgradeFinding.Decision(
            Code,
            "metadata",
            manual ? "resolveBinding" : "migrateBinding",
            manual ? UpgradeSeverity.Manual : UpgradeSeverity.Info,
            manual ? UpgradeDisposition.Manual : automatic,
            sites
        ) with
        {
            Detail = this,
        };
    }
}
