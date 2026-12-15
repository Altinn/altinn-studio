using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Captures the documents at the time of the layout conversion. Earlier steps may have edited both
/// the process and the layouts since source analysis. Planning itself requires no checkout.
/// </summary>
internal sealed class LayoutSetsToTaskUiMigrator(UpgradeApp app)
{
    public MigrationResult Plan() => ToResult(ReadLayoutPlan());

    internal LayoutSetPlan ReadLayoutPlan()
    {
        var layoutSetsPath = app.UiPath.Combine(AppPaths.LayoutSetsFileName);
        if (app.Read(layoutSetsPath) is not { } layoutSetsFile)
            return new LayoutSetPlan();

        return LayoutSetMigration.Plan(ReadUi(app), app.ReadBindings(), layoutSetsFile.Bytes.ToArray(), app.UiPath);
    }

    internal MigrationResult ToResult(LayoutSetPlan plan)
    {
        var findings = new List<UpgradeFinding>(plan.Findings);
        if (plan.LayoutSetsDeleted)
        {
            UpgradeEvidence[] evidence =
            [
                .. plan
                    .Edits.Where(static edit => edit is not WorkspaceEdit.DeleteEmptyDirectory)
                    .Select(edit => UpgradeEvidence.File(app.EvidencePath(edit.Path))),
            ];
            findings.Add(
                UpgradeFinding.Changed(
                    "layouts.movedFolders",
                    $"Migrated {plan.MigratedFolderCount} UI folder(s)",
                    evidence
                )
            );
            findings.Add(
                UpgradeFinding.Changed(
                    "layouts.movedFolders",
                    $"Folder operations: {plan.RenamedFolderCount} renamed, {plan.CopiedFolderCount} copied, {plan.DeletedSourceFolderCount} deleted source folder(s)",
                    evidence
                )
            );
            if (plan.MigratedGlobalSettings)
                findings.Add(
                    UpgradeFinding.Changed(
                        "layouts.movedFolders",
                        $"Migrated global uiSettings to {AppPaths.UiSettings}",
                        [UpgradeEvidence.File(AppPaths.UiSettings)]
                    )
                );
        }
        else if (plan.Findings.Count == 0)
            findings.Add(UpgradeFinding.Skip("layouts.noLayoutSets", "No layout-sets.json found, skipping migration"));

        return new MigrationResult(findings, edits: plan.Edits);
    }

    private static Dictionary<string, byte[]> ReadUi(UpgradeApp app)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in app.EnumerateFiles(app.UiPath, "*", recursive: true, skipBuildOutput: false))
        {
            var relative =
                file.RelativeTo(app.UiPath)?.Value
                ?? throw new IOException($"Invalid layout document path: {file.Value}");
            if (string.Equals(relative, AppPaths.LayoutSetsFileName, app.PathComparison))
                continue;
            var content = app.Read(file) ?? throw new IOException($"App file disappeared: {file.Value}");
            files.Add(relative, content.Bytes.ToArray());
        }
        return files;
    }

    internal static HashSet<string> CollectSubformLayoutSetReferences(UpgradeApp app) =>
        LayoutSetReader.SubformReferences(
            app.EnumerateDirectories(app.UiPath)
                .Select(folder => folder.Combine(AppPaths.LayoutsFolderName))
                .SelectMany(layouts => app.EnumerateFiles(layouts, "*.json", recursive: false, skipBuildOutput: false))
                .Select(file => app.Read(file)?.Bytes.ToArray())
                .OfType<byte[]>()
        );
}
