using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class FormLayoutSet : IMigration
{
    public string Id => "layouts.form";
    public string Name => "Form layout set";

    public void Define(MigrationBuilder migration)
    {
        var sets = migration.Edits(FormsAppFiles.LayoutSets);
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var ui = migration.Edits(FormsAppFiles.UiFiles);
        migration.Runs(run =>
        {
            if (run.Open(sets) is not null)
                return;
            var files = run.Open(ui);
            if (files.Count == 0)
            {
                run.Report(Finding.Failed("checkout.missingUi", $"The app has no {AppPaths.Ui} folder."));
                return;
            }
            if (run.Read(metadata) is not { } app)
            {
                run.Report(Finding.Failed("checkout.missingMetadata", $"The app has no {AppPaths.Metadata}."));
                return;
            }
            if (Binding(run, app) is not { } binding)
                return;
            var paths = files.Select(file => file.Path.Value).ToHashSet(StringComparer.Ordinal);
            bool layouts = paths.Any(path => path.StartsWith("App/ui/layouts/", StringComparison.Ordinal));
            if (layouts && paths.Any(path => path.StartsWith("App/ui/form/layouts/", StringComparison.Ordinal)))
            {
                run.Report(
                    Finding.Failed(
                        "layouts.occupied",
                        "App/ui/form/layouts already contains files. Move them before upgrading."
                    )
                );
                return;
            }
            var moves = new List<(RawFile File, AppPath To)>();
            foreach (var file in files)
            {
                var relative = file.Path.Value[(AppPaths.Ui.Length + 1)..];
                var destination = relative switch
                {
                    "Settings.json" or "RuleHandler.js" or "RuleConfiguration.json" => relative,
                    "FormLayout.json" when !layouts => "layouts/" + relative,
                    _ when relative.StartsWith("layouts/", StringComparison.Ordinal) => relative,
                    _ => null,
                };
                if (destination is null)
                    continue;
                var to = AppPath.Parse(AppPaths.Ui + "/form/" + destination);
                if (paths.Contains(to.Value))
                {
                    run.Report(
                        Finding.Failed(
                            "layouts.occupied",
                            $"Cannot move {file.Path} because {to} already exists.",
                            [new Evidence(file.Path), new Evidence(to)]
                        )
                    );
                    return;
                }
                moves.Add((file, to));
            }
            foreach (var (file, to) in moves)
            {
                run.Move(file, to);
                run.Report(
                    Finding.Changed(
                        "layouts.moved",
                        $"Moved {file.Path} to {to}.",
                        [new Evidence(file.Path), new Evidence(to)]
                    )
                );
            }
            var mapping = run.Create(sets, FormsLayoutSetsDocument.Empty);
            V8LayoutSetsWriter.AddSet(mapping.Edit, "form", binding.DataType, binding.Task);
            run.Report(
                Finding.Changed(
                    "layouts.created",
                    $"Created the form layout set for {binding.DataType} and task {binding.Task}.",
                    [new Evidence(mapping.Path)]
                )
            );
        });
    }

    private static (string DataType, string Task)? Binding(
        MigrationRun run,
        ReadFile<FormsApplicationMetadataDocument> app
    )
    {
        var model = Frontend3ApplicationMetadataParser.FormBinding(app.Document, out var problems);
        foreach (var problem in problems)
        {
            run.Report(
                Finding.Warning(
                    "layouts.invalidModel",
                    $"Could not read {problem.Path} in {app.Path}.",
                    [new Evidence(app.Path, problem.Range.Start.Line, problem.Path)]
                )
            );
        }
        if (model is not null)
            return model;
        run.Report(
            Finding.Warning(
                "layouts.noModel",
                "Add a data model with an id, appLogic.classRef and taskId to applicationmetadata.json and run the upgrade again.",
                [new Evidence(app.Path)]
            )
        );
        return null;
    }
}
