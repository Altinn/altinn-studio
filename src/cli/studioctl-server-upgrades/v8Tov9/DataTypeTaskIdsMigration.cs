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

        var actions = TaskBindingPolicy.Decide(document);
        if (actions.Count == 0)
            return new MigrationResult();

        var findings = Describe(document, actions, canEdit);
        if (!canEdit || actions.All(a => a.Edit == TaskIdEdit.Keep))
            return new MigrationResult { Findings = findings };

        var edits = new TaskIdEdit[document.DataTypes.Count];
        foreach (var action in actions)
            edits[action.Index] = action.Edit;
        var text = MetadataTaskIds.Apply(document, edits);
        if (!TaskBindingPolicy.PreservesBindings(document, MetadataBindings.Parse(text), edits))
            return DocumentIssue("metadata.verificationFailed", failed: true);

        var updated = Utf8TextFile.ReplaceSource(path, bytes, text) with
        {
            AcceptsLaterRevision = candidate => TaskBindingPolicy.PreservesBindings(document, Parse(candidate), edits),
        };
        return new MigrationResult { Findings = findings, Edits = [updated] };
    }

    private static MetadataBindings? Parse(ReadOnlySpan<byte> bytes)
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

    private static UpgradeFinding[] Describe(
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
