using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>Task and PDF plans must agree about the bindings that can safely move from v8 to v9.</summary>
internal static class TaskBindingPolicy
{
    internal readonly record struct Decision(int Index, string Code, TaskIdEdit Edit = TaskIdEdit.Keep);

    internal static List<Decision> Decide(MetadataBindings document)
    {
        var actions = new List<Decision>();
        for (var i = 0; i < document.DataTypes.Count; i++)
        {
            if (Decide(i, document.DataTypes[i]) is { } action)
                actions.Add(action);
        }
        return actions;
    }

    internal static Decision? Decide(int index, DataTypeBinding binding)
    {
        if (binding.TaskId is not { } property)
            return null;
        // The edit and its verification are positional. Two array entries with the same ID
        // keep their own bindings. Two ID properties on one entry are ambiguous.
        if (string.IsNullOrEmpty(binding.Id) || binding.HasDuplicateId)
            return new(index, "metadata.ambiguousDataType");

        var edit = binding.SafeTaskIdEdit;
        var code = edit switch
        {
            TaskIdEdit.ReplaceWithList => "metadata.convertTaskId",
            TaskIdEdit.Remove when property.Value is { Length: > 0 } => "metadata.redundantTaskId",
            TaskIdEdit.Remove => "metadata.emptyTaskId",
            _ when binding.TaskIdDeclarations.Count > 1 || binding.HasDuplicateTaskIds => "metadata.duplicateBinding",
            _ when property.Kind == TaskIdKind.Invalid => "metadata.invalidTaskId",
            _ when binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array) => "metadata.invalidTaskIds",
            _ => "metadata.conflictingBinding",
        };
        return new(index, code, edit);
    }
}
