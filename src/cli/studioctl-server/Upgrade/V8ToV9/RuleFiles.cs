using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Deletes the rules of a layout set when none is left in them: <c>RuleConfiguration.json</c>, and the
/// <c>RuleHandler.js</c> with the functions they call. v9 reads neither. The migrations before this one remove each
/// rule they convert, so a rule that is left is one a person still has to convert, and the files are kept for it.
/// It also removes the items in the app's project that copy the handlers, even when it keeps the files, as the v9 app
/// template has none.
/// </summary>
internal sealed class RuleFiles : IMigration
{
    private const string HandlerName = "RuleHandler.js";

    public string Id => "layouts.ruleFiles";
    public string Name => "Rule files";
    public string CleanMessage => "No layout set has rule files, and the project copies none";

    public void Define(MigrationBuilder migration)
    {
        var configurations = migration.Edits(FormsAppFiles.RuleConfigurations);
        var handlers = migration.Edits(FormsAppFiles.RuleHandlers);
        var project = migration.Edits(FormsAppFiles.Project);
        migration.Runs(run =>
        {
            var kept = new HashSet<AppPath>();
            foreach (var file in run.Open(configurations))
            {
                if (file.Document.ConditionalRendering.Count > 0 || file.Document.DataProcessing.Count > 0)
                {
                    kept.Add(Folder(file.Path));
                    run.Report(
                        Finding.Manual(
                            "layouts.keptRules",
                            $"Kept {file.Path} and the {HandlerName} beside it, because rules that v9 does not read are "
                                + "left in it. Write each as v9 does, remove it, and run the upgrade again.",
                            [new Evidence(file.Path)]
                        )
                    );
                    continue;
                }

                run.Delete(file);
                run.Report(
                    Finding.Changed(
                        "layouts.retiredRules",
                        $"Deleted {file.Path}, which has no rules left.",
                        [new Evidence(file.Path)]
                    )
                );
            }

            List<string> items = ["**/" + HandlerName];
            foreach (var file in run.Open(handlers))
            {
                items.Add(AppPaths.ProjectRelative(file.Path.Value));
                // A handler without rules beside it has nothing that calls its functions.
                if (kept.Contains(Folder(file.Path)))
                {
                    continue;
                }

                run.Delete(file);
                run.Report(
                    Finding.Changed(
                        "layouts.retiredRules",
                        $"Deleted {file.Path}, which no rule calls.",
                        [new Evidence(file.Path)]
                    )
                );
            }

            if (run.Open(project) is { } projectFile)
            {
                var writer = new ProjectFileWriter(projectFile.Edit);
                var removed = false;
                foreach (var item in items)
                {
                    removed |= writer.RemoveFileItems(item);
                }

                if (removed)
                {
                    run.Report(
                        Finding.Changed(
                            "layouts.ruleHandlerItemRemoved",
                            $"Removed the items that copy {HandlerName} from {projectFile.Path}. v9 does not read the file.",
                            [new Evidence(projectFile.Path, Symbol: HandlerName)]
                        )
                    );
                }
            }
        });
    }

    private static AppPath Folder(AppPath file) =>
        file.Parent ?? throw new InvalidOperationException("A rule file is in a layout set's folder.");
}
