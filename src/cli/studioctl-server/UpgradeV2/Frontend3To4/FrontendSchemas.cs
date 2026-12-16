using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class FrontendSchemas : IMigration
{
    public string Id => "frontend.schemas";
    public string Name => "Frontend schema references";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.Edits(FormsAppFiles.MetadataSchema);
        var sets = migration.Edits(FormsAppFiles.LayoutSetsSchema);
        var footer = migration.Edits(FormsAppFiles.FooterSchema);
        var texts = migration.Edits(FormsAppFiles.TextSchemas);
        var settings = migration.Edits(FormsAppFiles.SettingsSchemas);
        var layouts = migration.Edits(FormsAppFiles.PageSchemas);
        var textFiles = migration.Reads(FormsAppFiles.TextFiles);
        var folders = migration.Reads(FormsAppFiles.UiFolderFiles);
        migration.Runs(run =>
        {
            if (run.Read(textFiles).Count == 0)
            {
                run.Report(Finding.Failed("checkout.missingTexts", $"The app has no {AppPaths.Texts} folder."));
                return;
            }
            if (run.Open(sets) is not { } mapping)
            {
                run.Report(
                    Finding.Failed(
                        "layouts.schemasRequireSets",
                        "Create layout-sets.json before upgrading schema references."
                    )
                );
                return;
            }
            if (run.Open(metadata) is not { } app)
            {
                run.Report(Finding.Failed("checkout.missingMetadata", $"The app has no {AppPaths.Metadata}."));
                return;
            }
            Set(app, "application/application-metadata");
            Set(mapping, "layout/layout-sets");
            if (run.Open(footer) is { } links)
                Set(links, "layout/footer");
            foreach (var file in run.Open(texts))
                Set(file, "text-resources/text-resources");
            foreach (var file in run.Open(settings))
                Set(file, "layout/layoutSettings");
            foreach (var file in run.Open(layouts))
                Set(file, "layout/layout");
            foreach (var folder in UiFolders.Group(run.Read(folders)))
            {
                var path = AppPath.Parse(AppPaths.TaskSettings(folder.Key));
                if (!folder.Contains(path))
                    run.Report(
                        Finding.Warning(
                            "layouts.missingSettings",
                            $"Could not find {path} to set its schema.",
                            [new Evidence(path)]
                        )
                    );
                if (UiFolders.Layouts(folder).Length == 0)
                    run.Report(UiFolders.MissingLayouts(folder.Key));
            }

            void Set(OpenFile<JsonSchemaDocument> file, string name)
            {
                var uri = $"https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/{name}.schema.v1.json";
                if (new JsonSchemaWriter(file.Edit).SetSchemaFirst(uri))
                    run.Report(
                        Finding.Changed(
                            "schema.updated",
                            $"Set the frontend 4 schema in {file.Path}.",
                            [new Evidence(file.Path)]
                        )
                    );
            }
        });
    }
}
