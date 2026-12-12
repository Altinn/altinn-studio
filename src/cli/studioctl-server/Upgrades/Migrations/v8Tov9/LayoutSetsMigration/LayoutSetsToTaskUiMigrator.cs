using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Captures the documents at the time of the layout conversion. Earlier steps may have edited both
/// the process and the layouts since source analysis. Planning itself requires no checkout.
/// </summary>
internal sealed class LayoutSetsToTaskUiMigrator(AppFiles app, CandidateWriter edits = default) : AppSource
{
    public LayoutSetPlan Migrate()
    {
        if (app.ReadLayoutSets() is not { } mapping)
            return new LayoutSetPlan();

        var ui = AppFiles.UiDirectory(app.Root);
        var plan = LayoutSetMigration.Plan(ReadUi(ui), app.ReadBindings(), mapping);
        if (plan.Edits.Count == 0)
            return plan;

        var batch = plan.Edits.Select(edit => edit with { Path = Path.Combine(ui, edit.Path) }).ToList();
        edits.Apply(batch);
        foreach (var source in plan.RetiredFolders)
            edits.RetireDirectory(Path.Combine(ui, source));
        return plan;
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
