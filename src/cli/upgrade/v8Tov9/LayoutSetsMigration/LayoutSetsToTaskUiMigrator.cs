using Altinn.Studio.Common.AppEditing;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppUpgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Captures the documents at the time of the layout conversion. Earlier steps may have edited both
/// the process and the layouts since source analysis. Planning itself requires no checkout.
/// </summary>
internal sealed class LayoutSetsToTaskUiMigrator(
    string projectFolder,
    Action<IReadOnlyList<DocumentEdit>>? apply = null
) : AppSource
{
    public LayoutSetPlan Migrate()
    {
        var ui = new TaskUiSettings(projectFolder).UiFolder;
        if (ui is null || !File.Exists(Path.Combine(ui, TaskUiSettings.LayoutSetsFileName)))
            return new LayoutSetPlan();

        var files = ReadUi(ui);
        var plan = LayoutSetMigration.Plan(files, ReadBindings());
        if (plan.Edits.Count == 0)
            return plan;

        var edits = plan.Edits.Select(edit => edit with { Path = Path.Combine(ui, edit.Path) }).ToList();
        (apply ?? DocumentEdit.ApplyAll)(edits);
        foreach (var source in plan.RetiredFolders)
            RemoveEmptyFolders(Path.Combine(ui, source));
        return plan;
    }

    private TaskBindings ReadBindings()
    {
        var reader = new TaskBindingReader();
        foreach (var name in new[] { TaskBindingReader.Process, TaskBindingReader.Metadata })
        {
            if (AppFiles.Resolve(projectFolder, name["App/".Length..]) is { } file && TryCreatePath(name, out var path))
                reader.Read(path, File.ReadAllBytes(file));
        }
        return reader.Build();
    }

    private static Dictionary<string, byte[]> ReadUi(string ui)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(ui, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(ui, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!TryCreatePath("App/ui/" + relative, out _))
                throw new IOException($"Invalid layout document path: {relative}");
            files.Add(relative, File.ReadAllBytes(file));
        }
        return files;
    }

    // An unplanned file must survive even if it appears while the plan is being applied.
    private static void RemoveEmptyFolders(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var child in Directory.EnumerateDirectories(folder))
            RemoveEmptyFolders(child);
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }

    internal static HashSet<string> CollectSubformLayoutSetReferences(string uiPath) =>
        LayoutSetReader.SubformReferences(
            Directory
                .EnumerateDirectories(uiPath)
                .Select(folder => Path.Combine(folder, "layouts"))
                .Where(Directory.Exists)
                .SelectMany(folder => Directory.EnumerateFiles(folder, "*.json"))
                .Select(File.ReadAllBytes)
        );
}
