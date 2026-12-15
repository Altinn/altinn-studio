using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which rules of when components are hidden cannot be read. The migration that converts them leaves one it
/// cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class RuleConfigurations : IMigration
{
    public string Id => "layouts.ruleConfigurations";
    public string Name => "Rule configurations";
    public string CleanMessage => "Every rule of when components are hidden can be read";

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
                    if (!parser.TryParse(rule, out _, out var problem))
                        run.Report(Finding.Unreadable(file.Path, problem));
                }
            }
        });
    }
}
