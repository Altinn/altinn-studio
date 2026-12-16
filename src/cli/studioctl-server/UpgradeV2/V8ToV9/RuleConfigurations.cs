using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which conditional rendering and data processing rules cannot be read. The migrations that convert them leave
/// any rule they cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class RuleConfigurations : IMigration
{
    public string Id => "layouts.ruleConfigurations";
    public string Name => "Rule configurations";
    public string CleanMessage => "Every rule in the rule configurations can be read";

    public void Define(MigrationBuilder migration)
    {
        var configurations = migration.ReadsSource(FormsAppFiles.RuleConfigurations);
        migration.Runs(run =>
        {
            foreach (var file in run.Read(configurations))
            {
                var parser = new V8RuleConfigurationParser(file.Document);
                foreach (var rule in file.Document.ConditionalRendering)
                {
                    if (!parser.TryParse(rule, out V8ConditionalRendering? _, out var problem))
                        run.Report(Finding.Unreadable(file.Path, problem));
                }
                foreach (var rule in file.Document.DataProcessing)
                {
                    if (!parser.TryParse(rule, out V8DataProcessingRule? _, out var problem))
                        run.Report(Finding.Unreadable(file.Path, problem));
                }
            }
        });
    }
}
