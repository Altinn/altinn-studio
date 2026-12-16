using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Deletes the rules of a layout set when none is left in them: <c>RuleConfiguration.json</c>, and the
/// <c>RuleHandler.js</c> with the functions they call. v9 reads neither. The migrations before this one remove each
/// rule they convert, so a rule that is left is one a person still has to convert, and the files are kept for it.
/// </summary>
internal sealed class RuleFiles : IMigration
{
    private const string HandlerName = "RuleHandler.js";

    public string Id => "layouts.ruleFiles";
    public string Name => "Rule files";
    public string CleanMessage => "No layout set has rule files";

    public void Define(MigrationBuilder migration)
    {
        var configurations = migration.Edits(FormsAppFiles.RuleConfigurations);
        var handlers = migration.Edits(FormsAppFiles.RuleHandlers);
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

            // A handler without rules beside it has nothing that calls its functions.
            foreach (var file in run.Open(handlers).Where(file => !kept.Contains(Folder(file.Path))))
            {
                run.Delete(file);
                run.Report(
                    Finding.Changed(
                        "layouts.retiredRules",
                        $"Deleted {file.Path}, which no rule calls.",
                        [new Evidence(file.Path)]
                    )
                );
            }
        });
    }

    private static AppPath Folder(AppPath file) =>
        file.Parent ?? throw new InvalidOperationException("A rule file is in a layout set's folder.");
}
