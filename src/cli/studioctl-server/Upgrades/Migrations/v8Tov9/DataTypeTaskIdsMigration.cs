using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Chooses what can be carried from v8 to v9. Common owns both interpretations of the file.
/// A diagnostic on the effective value alone cannot tell us whether its declaration is safe to edit.
/// </summary>
internal static class DataTypeTaskIdsMigration
{
    internal static MigrationResult Plan(MetadataRevision? source, bool canEdit = true)
    {
        if (source is null)
            return new MigrationResult();

        var document = source.Bindings;
        if (document is null || document.HasInvalidDataTypes)
            return DocumentIssue(source.Path, "metadata.unreadable");
        if (document.HasDuplicateDataTypes)
            return DocumentIssue(source.Path, "metadata.duplicateDataTypes");

        var actions = TaskBindingPolicy.Decide(document);
        var findings = Describe(source.Path, document, actions, canEdit);
        foreach (var duplicate in new DataTypeDeclarations(document).Duplicates)
        {
            findings.Add(
                UpgradeFinding.Decision(
                    "metadata.repeatedId",
                    "metadata",
                    "reviewDataTypeId",
                    UpgradeSeverity.Review,
                    UpgradeDisposition.Advisory,
                    [.. duplicate.Indices.Select(i => new UpgradeEvidence(source.Path.Value, 0, $"dataTypes[{i}].id"))]
                ) with
                {
                    Subject = duplicate.Id,
                }
            );
        }
        if (!canEdit || actions.All(a => a.Edit == TaskIdEdit.Keep))
            return new MigrationResult(findings: findings);

        var edits = new TaskIdEdit[document.DataTypes.Count];
        foreach (var action in actions)
            edits[action.Index] = action.Edit;
        var text = document.ApplyTaskIdEdits(edits);
        if (!TaskBindingPolicy.Preserves(document, MetadataBindings.Parse(text), edits))
            return DocumentIssue(source.Path, "metadata.verificationFailed", failed: true);

        var updated = source.Replace(text) with
        {
            AcceptsLaterRevision = candidate =>
                TaskBindingPolicy.Preserves(document, MetadataRevision.Parse(candidate), edits),
        };
        return new MigrationResult(findings: findings, edits: [updated]);
    }

    private static List<UpgradeFinding> Describe(
        AppFilePath path,
        MetadataBindings document,
        List<TaskBindingPolicy.Decision> actions,
        bool canEdit
    )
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
            var check = V9TaskIdFinding.Check(binding);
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
                    new UpgradeEvidence(path.Value, line, "") with
                    {
                        Binding = new TaskBindingLocation(
                            action.Index,
                            binding.Id,
                            declaration.Value,
                            diagnostic,
                            start,
                            declaration.End
                        )
                        {
                            TaskIds = binding.TaskIdsKind == TaskIdsKind.Array ? binding.ListedTasks : null,
                        },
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

    private static MigrationResult DocumentIssue(AppFilePath path, string code, bool failed = false) =>
        new MigrationResult(
            findings:
            [
                UpgradeFinding.Decision(
                    code,
                    "metadata",
                    "checkMetadata",
                    failed ? UpgradeSeverity.Error : UpgradeSeverity.Manual,
                    failed ? UpgradeDisposition.Failed : UpgradeDisposition.Manual,
                    [new UpgradeEvidence(path.Value, 0, "dataTypes")]
                ),
            ]
        );
}
