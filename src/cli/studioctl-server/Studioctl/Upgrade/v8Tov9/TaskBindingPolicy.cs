using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>The migration decision for a data type's legacy <c>taskId</c> declaration.</summary>
internal enum TaskBindingAction
{
    ConvertTaskId,
    EmptyTaskId,
    RedundantTaskId,
    InvalidTaskId,
    InvalidTaskIds,
    ConflictingBinding,
    DuplicateBinding,
    AmbiguousDataType,
}

/// <summary>Task and PDF plans must agree about the bindings that can safely move from v8 to v9.</summary>
internal static class TaskBindingPolicy
{
    internal static TaskBindingAction? Decide(DataTypeDeclaration binding)
    {
        if (binding.TaskId is null)
            return null;
        // Two array entries with the same ID keep their own bindings. Two ID properties on one entry
        // are ambiguous even if the app can read the last one.
        if (string.IsNullOrEmpty(binding.Id) || binding.HasDuplicateId)
            return TaskBindingAction.AmbiguousDataType;
        if (binding.TaskIdDeclarations.Count > 1 || binding.HasDuplicateTaskIds)
            return TaskBindingAction.DuplicateBinding;

        var source = new V8TaskBinding(binding);
        if (!source.IsReadable)
            return TaskBindingAction.InvalidTaskId;
        if (binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array))
            return TaskBindingAction.InvalidTaskIds;
        if (source.TaskId is null)
            return TaskBindingAction.EmptyTaskId;
        if (binding.TaskIdsKind == TaskIdsKind.Missing)
            return TaskBindingAction.ConvertTaskId;
        return new V9TaskBinding(binding).IsBoundTo(source.TaskId)
            ? TaskBindingAction.RedundantTaskId
            : TaskBindingAction.ConflictingBinding;
    }

    internal static TaskIdEdit Edit(TaskBindingAction action) =>
        action switch
        {
            TaskBindingAction.ConvertTaskId => TaskIdEdit.ReplaceWithList,
            TaskBindingAction.EmptyTaskId or TaskBindingAction.RedundantTaskId => TaskIdEdit.Remove,
            _ => TaskIdEdit.Keep,
        };

    internal static UpgradeFinding Report(
        TaskBindingAction action,
        IReadOnlyList<(string? DataTypeId, string? TaskId, UpgradeEvidence Evidence)> sites,
        bool canEdit
    )
    {
        var manual = Edit(action) == TaskIdEdit.Keep;
        var blocked = !manual && !canEdit;
        var code = action switch
        {
            TaskBindingAction.ConvertTaskId => "metadata.convertTaskId",
            TaskBindingAction.EmptyTaskId => "metadata.emptyTaskId",
            TaskBindingAction.RedundantTaskId => "metadata.redundantTaskId",
            TaskBindingAction.InvalidTaskId => "metadata.invalidTaskId",
            TaskBindingAction.InvalidTaskIds => "metadata.invalidTaskIds",
            TaskBindingAction.ConflictingBinding => "metadata.conflictingBinding",
            TaskBindingAction.DuplicateBinding => "metadata.duplicateBinding",
            TaskBindingAction.AmbiguousDataType => "metadata.ambiguousDataType",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };

        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        var ids = string.Join(", ", sites.Select(b => $"'{b.DataTypeId ?? "<unknown>"}'").Distinct());
        var message = blocked
            ? $"Skipped taskId migration for data type(s) {ids} in {file}. Resolve the prerequisite and rerun the upgrade."
            : action switch
            {
                TaskBindingAction.ConvertTaskId =>
                    $"Replaced taskId with taskIds on data type(s) {ids} in {file}; v9 reads only taskIds.",
                TaskBindingAction.RedundantTaskId =>
                    $"Removed taskId from data type(s) {ids} in {file}: their taskIds lists the same task, and v9 reads only taskIds.",
                TaskBindingAction.EmptyTaskId =>
                    $"Removed the empty taskId from data type(s) {ids} in {file}: it bound them to no task.",
                TaskBindingAction.InvalidTaskId =>
                    $"Data type(s) {ids} in {file} have a taskId that is not a string, and v9 cannot read the file with it. Replace it with \"taskIds\": [\"<task id>\"], or remove it.",
                TaskBindingAction.InvalidTaskIds =>
                    $"Data type(s) {WithTasks(sites)} in {file} have a taskIds that is not a list of task ids. Make taskIds the list of their tasks, and remove taskId.",
                TaskBindingAction.ConflictingBinding =>
                    $"Data type(s) {WithTasks(sites)} in {file} have conflicting task bindings. Keep the intended tasks in taskIds and remove taskId.",
                TaskBindingAction.DuplicateBinding =>
                    $"Data type(s) {ids} in {file} have repeated task bindings. Keep one taskIds property per data type and remove the old taskId declarations.",
                TaskBindingAction.AmbiguousDataType =>
                    $"Give each data type in {file} one unique ID before migrating task bindings for {ids}.",
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };

        UpgradeEvidence[] evidence = [.. sites.Select(site => site.Evidence)];
        if (manual)
            return UpgradeFinding.Manual(code, message, evidence);
        return canEdit ? UpgradeFinding.Changed(code, message, evidence) : UpgradeFinding.Skip(code, message, evidence);
    }

    private static string WithTasks(
        IReadOnlyList<(string? DataTypeId, string? TaskId, UpgradeEvidence Evidence)> sites
    ) => string.Join(", ", sites.Select(b => $"'{b.DataTypeId ?? "<unknown>"}' (taskId '{b.TaskId}')"));

    // The PDF migration can run before conversion, after it, or on a partially upgraded app. It must
    // never erase a flag when the two versions disagree about which task needs the PDF.
    internal static ValueList<string>? TasksForPdf(DataTypeDeclaration binding)
    {
        if (
            binding.HasDuplicateTaskIds
            || binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
            || (Decide(binding) is { } action && Edit(action) == TaskIdEdit.Keep)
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
    internal static bool Preserves(
        FormsApplicationMetadata source,
        FormsApplicationMetadata? candidate,
        ReadOnlySpan<TaskIdEdit> edits
    )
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
                Decide(before) is not { } action
                || Edit(action) != edits[i]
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
