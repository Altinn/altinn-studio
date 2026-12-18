using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class MissingSettings : IMigration
{
    public string Id => "layouts.missingSettings";
    public string Name => "Missing layout settings";

    public void Define(MigrationBuilder migration)
    {
        var sets = migration.Reads(FormsAppFiles.LayoutSets);
        var folders = migration.Reads(FormsAppFiles.UiFolderFiles);
        var settings = migration.Edits(FormsAppFiles.UiFolderSettings);
        migration.Runs(run =>
        {
            if (run.Read(sets) is not { } mapping)
            {
                run.Report(
                    Finding.Failed(
                        "layouts.settingsRequireSets",
                        "Create layout-sets.json before upgrading layout settings."
                    )
                );
                return;
            }
            foreach (var folder in UiPaths.Group(run.Read(folders)))
            {
                var path = AppPath.Parse(AppPaths.TaskSettings(folder.Key));
                var layouts = UiFolders.Layouts(folder);
                if (layouts.Length == 0)
                {
                    run.Report(UiFolders.MissingLayouts(folder.Key, mapping.Document));
                    continue;
                }
                if (folder.Contains(path))
                    continue;
                var pages = layouts
                    .Where(p =>
                        p.Directory == $"{path.Directory}/layouts"
                        && p.FileName.EndsWith(".json", StringComparison.Ordinal)
                    )
                    .Select(p => p.FileName[..^5]);
                var file = run.Create(settings, path, FormsUiSettingsDocument.Empty);
                var writer = new FormsPageSettingsWriter(file.Edit);
                writer.SetSchema("https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json");
                writer.SetPageOrder(pages);
                run.Report(
                    Finding.Changed(
                        "layouts.settingsCreated",
                        $"Created {path} with the page order.",
                        [new Evidence(path)]
                    )
                );
            }
        });
    }
}
