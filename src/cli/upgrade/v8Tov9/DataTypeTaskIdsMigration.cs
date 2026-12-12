using System.Text;
using Altinn.Studio.Common.AppEditing;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppUpgrade.v8Tov9;

/// <summary>
/// Chooses what can be carried from v8 to v9. Common owns both interpretations of the file.
/// A diagnostic on the effective value alone cannot tell us whether its declaration is safe to edit.
/// </summary>
internal static class DataTypeTaskIdsMigration
{
    private const string MetadataPath = "config/applicationmetadata.json";

    internal static Task<MigrationResult> Analyze(string projectFolder, CancellationToken cancellationToken) =>
        Read(projectFolder, false, cancellationToken);

    private static async Task<MigrationResult> Read(
        string projectFolder,
        bool canEdit,
        CancellationToken cancellationToken
    )
    {
        var file = AppFiles.Resolve(projectFolder, MetadataPath);
        if (file is null)
            return new MigrationResult();

        var bytes = await File.ReadAllBytesAsync(file, cancellationToken);
        return Plan(file, bytes, canEdit);
    }

    internal static Task<MigrationResult> Plan(string projectFolder, CancellationToken cancellationToken) =>
        Read(projectFolder, true, cancellationToken);

    internal static MigrationResult Plan(string path, byte[] bytes, bool canEdit = true)
    {
        var document = Parse(bytes);
        if (document is null || document.HasInvalidDataTypes)
            return DocumentIssue("metadata.unreadable");
        if (document.HasDuplicateDataTypes)
            return DocumentIssue("metadata.duplicateDataTypes");

        var actions = Decide(document);
        if (actions.Count == 0)
            return new MigrationResult();

        var findings = Describe(document, actions, canEdit);
        if (!canEdit || actions.All(a => a.Edit == TaskIdEdit.Keep))
            return new MigrationResult { Findings = findings };

        var edits = new TaskIdEdit[document.DataTypes.Count];
        foreach (var action in actions)
            edits[action.Index] = action.Edit;
        var text = MetadataTaskIds.Apply(document, edits);
        var updated = Utf8TextFile.ReplaceSource(path, bytes, text);
        if (!PreservesBindings(document, MetadataBindings.Parse(text), edits))
            return DocumentIssue("metadata.verificationFailed", failed: true);

        return new MigrationResult { Findings = findings, Edits = [updated] };
    }

    private static MetadataBindings? Parse(byte[] bytes)
    {
        try
        {
            return MetadataBindings.Parse(Utf8TextFile.Decode(bytes).Text);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private sealed record Decision(int Index, string Code, TaskIdEdit Edit = TaskIdEdit.Keep);

    // PDF generation also depends on the task binding. An unresolved scalar must not be
    // silently retired by transforming a different property on the same data type.
    internal static IEnumerable<int> UnresolvedIndices(MetadataBindings document) =>
        Decide(document).Where(action => action.Edit == TaskIdEdit.Keep).Select(action => action.Index);

    private static List<Decision> Decide(MetadataBindings document)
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
            if (before.Id != after.Id || before.BoundTasks != after.BoundTasks)
                return false;
            if (
                edits is not null
                && edits[i] != TaskIdEdit.Keep
                && (
                    after.TaskId is not null
                    || after.HasDuplicateTaskIds
                    || after.TaskIdsKind is not (TaskIdsKind.Array or TaskIdsKind.Missing)
                )
            )
                return false;
        }
        return true;
    }

    private static UpgradeFinding[] Describe(MetadataBindings document, List<Decision> actions, bool canEdit)
    {
        var cursor = 0;
        var line = 1;
        var groups = new Dictionary<string, List<UpgradeEvidence>>(StringComparer.Ordinal);
        foreach (var action in actions)
        {
            if (!groups.TryGetValue(action.Code, out var locations))
            {
                locations = [];
                groups.Add(action.Code, locations);
            }
            var binding = document.DataTypes[action.Index];
            var check = binding.CheckV9();
            foreach (var declaration in binding.TaskIdDeclarations)
            {
                var start = declaration.ValueStart;
                while (cursor < start)
                {
                    var c = document.Source[cursor++];
                    if (c == '\n' || (c == '\r' && document.Source[cursor] != '\n'))
                        line++;
                }
                var diagnostic = check?.Start == start ? check.Code : null;
                locations.Add(
                    UpgradeEvidence.InApp(MetadataPath, line, "") with
                    {
                        Binding = new TaskBindingLocation(
                            action.Index,
                            binding.Id,
                            declaration.Value,
                            diagnostic,
                            start,
                            declaration.End
                        ),
                    }
                );
            }
        }

        return
        [
            .. actions
                .DistinctBy(a => a.Code)
                .Select(action =>
                {
                    var manual = action.Edit == TaskIdEdit.Keep;
                    var automatic = canEdit ? UpgradeDisposition.Verified : UpgradeDisposition.Blocked;
                    return UpgradeFinding.Decision(
                        action.Code,
                        "metadata",
                        manual ? "resolveBinding" : "migrateBinding",
                        manual ? UpgradeSeverity.Manual : UpgradeSeverity.Info,
                        manual ? UpgradeDisposition.Manual : automatic,
                        groups[action.Code]
                    );
                }),
        ];
    }

    private static MigrationResult DocumentIssue(string code, bool failed = false) =>
        new()
        {
            Findings =
            [
                UpgradeFinding.Decision(
                    code,
                    "metadata",
                    "checkMetadata",
                    failed ? UpgradeSeverity.Error : UpgradeSeverity.Manual,
                    failed ? UpgradeDisposition.Failed : UpgradeDisposition.Manual,
                    [UpgradeEvidence.InApp(MetadataPath, 0, "dataTypes")]
                ),
            ],
        };
}
