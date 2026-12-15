using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Chooses what can be carried from v8 to v9. Common owns both interpretations of the file.
/// A diagnostic on the effective value alone cannot tell us whether its declaration is safe to edit.
/// </summary>
internal static class DataTypeTaskIdsMigration
{
    internal static MigrationResult Plan(AppFile? source, bool canEdit = true)
    {
        if (source is null)
            return new MigrationResult();

        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        var document = source.TryDecodeUtf8(out var decoded) ? FormsApplicationMetadata.Parse(decoded.Text) : null;
        if (document is null || document.HasInvalidDataTypes)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.unreadable",
                        $"Could not read {file}. Check the UTF-8 encoding, JSON syntax and dataTypes array.",
                        [new UpgradeEvidence(source.RelativePath, 0, "dataTypes")]
                    ),
                ]
            );
        }
        if (document.HasDuplicateDataTypes)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.duplicateDataTypes",
                        $"Combine the declarations in {file} into one dataTypes array.",
                        [new UpgradeEvidence(source.RelativePath, 0, "dataTypes")]
                    ),
                ]
            );
        }

        var (edits, findings) = InspectBindings(source.RelativePath, document, canEdit);
        foreach (var duplicate in new DataTypeDeclarations(document).Duplicates)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "metadata.repeatedId",
                    $"More than one data type in {file} is named '{duplicate.Id}'. Review the declarations and their references together.",
                    [
                        .. duplicate.Indices.Select(i => new UpgradeEvidence(
                            source.RelativePath,
                            0,
                            $"dataTypes[{i}].id"
                        )),
                    ]
                )
            );
        }
        if (!canEdit || edits.All(edit => edit == TaskIdEdit.Keep))
            return new MigrationResult(findings: findings);

        var text = document.ApplyTaskIdEdits(edits);
        if (!TaskBindingPolicy.Preserves(document, FormsApplicationMetadata.Parse(text), edits))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Failed(
                        "metadata.verificationFailed",
                        $"The proposed edit to {file} did not preserve the intended task bindings.",
                        [new UpgradeEvidence(source.RelativePath, 0, "dataTypes")]
                    ),
                ]
            );
        }

        var updated = source.ReplaceUtf8(text) with
        {
            AcceptsLaterRevision = candidate =>
                TaskBindingPolicy.Preserves(document, MetadataEditor.ParseMetadata(candidate), edits),
        };
        return new MigrationResult(findings: findings, edits: [updated]);
    }

    private static (TaskIdEdit[] Edits, List<UpgradeFinding> Findings) InspectBindings(
        string path,
        FormsApplicationMetadata document,
        bool canEdit
    )
    {
        var cursor = 0;
        var line = 1;
        var edits = new TaskIdEdit[document.DataTypes.Count];
        var groups =
            new OrderedDictionary<
                TaskBindingAction,
                List<(string? DataTypeId, string? TaskId, UpgradeEvidence Evidence)>
            >();
        for (var index = 0; index < document.DataTypes.Count; index++)
        {
            var binding = document.DataTypes[index];
            if (TaskBindingPolicy.Decide(binding) is not { } action)
                continue;

            edits[index] = TaskBindingPolicy.Edit(action);
            if (!groups.TryGetValue(action, out var locations))
            {
                locations = [];
                groups.Add(action, locations);
            }
            foreach (var declaration in binding.TaskIdDeclarations)
            {
                var start = declaration.ValueStart;
                while (cursor < start)
                {
                    var c = document.Source[cursor++];
                    if (c == '\n' || (c == '\r' && document.Source[cursor] != '\n'))
                        line++;
                }
                locations.Add((binding.Id, declaration.Value, new UpgradeEvidence(path, line, binding.Id ?? "")));
            }
        }

        return (edits, [.. groups.Select(group => TaskBindingPolicy.Report(group.Key, group.Value, canEdit))]);
    }
}
