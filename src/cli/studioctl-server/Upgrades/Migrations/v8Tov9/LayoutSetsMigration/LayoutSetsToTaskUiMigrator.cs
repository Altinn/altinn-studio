using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Captures the documents at the time of the layout conversion. Earlier steps may have edited both
/// the process and the layouts since source analysis. Planning itself requires no checkout.
/// </summary>
internal sealed class LayoutSetsToTaskUiMigrator(UpgradeApp app) : AppSource
{
    public MigrationResult Plan() => ToResult(ReadLayoutPlan());

    internal LayoutSetPlan ReadLayoutPlan()
    {
        if (app.ReadLayoutSets() is not { } mapping)
            return new LayoutSetPlan();

        var ui = UpgradeApp.UiDirectory(app.Root);
        return LayoutSetMigration.Plan(ReadUi(ui), app.ReadBindings(), mapping);
    }

    internal MigrationResult ToResult(LayoutSetPlan plan)
    {
        var ui = UpgradeApp.UiDirectory(app.Root);
        var findings = new List<UpgradeFinding>(plan.Findings);
        if (plan.LayoutSetsDeleted)
        {
            UpgradeEvidence[] evidence =
            [
                .. plan.Edits.Select(edit => UpgradeEvidence.File($"{AppPaths.Ui}/{edit.Path}")),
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

        return new MigrationResult(
            findings,
            edits: [.. plan.Edits.Select(edit => edit with { Path = Path.Combine(ui, edit.Path) })],
            retirements:
            [
                .. plan.RetiredFolders.Select(folder => new DirectoryRetirement(
                    Path.Combine(ui, folder),
                    IncludeEmptyDescendants: true
                )),
            ]
        );
    }

    private static Dictionary<string, byte[]> ReadUi(string ui)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(ui, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(ui, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative == AppPaths.LayoutSetsFileName)
                continue;
            if (!TryCreatePath($"{AppPaths.Ui}/{relative}", out _))
                throw new IOException($"Invalid layout document path: {relative}");
            files.Add(relative, File.ReadAllBytes(file));
        }
        return files;
    }

    internal static HashSet<string> CollectSubformLayoutSetReferences(string uiPath) =>
        LayoutSetReader.SubformReferences(
            Directory
                .EnumerateDirectories(uiPath)
                .Select(folder => Path.Combine(folder, AppPaths.LayoutsFolderName))
                .Where(Directory.Exists)
                .SelectMany(folder => Directory.EnumerateFiles(folder, "*.json"))
                .Select(File.ReadAllBytes)
        );
}
