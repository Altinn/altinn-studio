using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class RuleFilesTests
{
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string Functions = "var conditionalRuleHandlerObject = { isYes: (obj) => obj.value === 'yes' };";

    private static bool Has(UpgradeRun run, string path) => run.Result.Find(AppPath.Parse(path)) is not null;

    private static IEnumerable<string> Found(UpgradeRun run) =>
        run.Step("layouts.ruleFiles").Findings.Select(finding => $"{finding.Code} {finding.Evidence[0].Path}");

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"data":{"ruleConnection":{},"conditionalRendering":{}}}""")]
    public async Task RuleFilesWithNoRuleLeftAreDeleted(string rules)
    {
        var app = TestApp.Empty().WithFile(Rules, rules).WithFile(Handler, Functions);

        var run = await UpgradeRun.Of(app, new RuleFiles());

        Assert.False(Has(run, Rules));
        Assert.False(Has(run, Handler));
        Assert.Equal(StepStatus.Completed, run.Step("layouts.ruleFiles").Status);
        Assert.Equal([$"layouts.retiredRules {Rules}", $"layouts.retiredRules {Handler}"], Found(run));
    }

    [Theory]
    [InlineData("""{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes"}}}}""")]
    [InlineData("""{"data":{"ruleConnection":{"sum":{"selectedFunction":"sum"}}}}""")]
    public async Task RuleFilesWithARuleLeftAreKeptForAPerson(string rules)
    {
        var app = TestApp
            .Empty()
            .WithFile(Rules, rules)
            .WithFile(Handler, Functions)
            .WithFile("App/ui/other/RuleHandler.js", Functions);

        var run = await UpgradeRun.Of(app, new RuleFiles());

        Assert.Equal(rules, run.Text(Rules));
        Assert.Equal(Functions, run.Text(Handler));
        Assert.False(Has(run, "App/ui/other/RuleHandler.js"));
        Assert.Equal(StepStatus.Manual, run.Step("layouts.ruleFiles").Status);
        Assert.Equal([$"layouts.keptRules {Rules}", "layouts.retiredRules App/ui/other/RuleHandler.js"], Found(run));
    }

    [Fact]
    public async Task TheRuleFilesAreDeletedWhenEveryRuleIsConverted()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Rules,
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}"""
            )
            .WithFile(Handler, Functions)
            .WithFile(
                "App/ui/form/layouts/Start.json",
                """{"data":{"layout":[{"id":"details","type":"Paragraph"}]}}"""
            );

        var run = await UpgradeRun.Of(app, new ConditionalRendering(), new RuleFiles());

        Assert.False(Has(run, Rules));
        Assert.False(Has(run, Handler));
        Assert.Contains("hidden", run.Text("App/ui/form/layouts/Start.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RuleFilesOfAnAppWithoutLayoutSetsAreLeftAsTheyAre()
    {
        // v8 reads them, and neither the conversion of the rules nor this migration takes them, as before.
        var app = TestApp.Empty().WithFile("App/ui/RuleConfiguration.json", "{}").WithFile("App/ui/RuleHandler.js", "");

        var run = await UpgradeRun.Of(app, new RuleFiles());

        Assert.True(Has(run, "App/ui/RuleConfiguration.json"));
        Assert.True(Has(run, "App/ui/RuleHandler.js"));
        Assert.Empty(run.Findings);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"data":{},"data":{}}""")]
    [InlineData("""{"data":{"ruleConnection":"malformed"}}""")]
    public async Task ARuleConfigurationThatCannotBeReadKeepsEveryRuleFile(string rules)
    {
        var app = TestApp
            .Empty()
            .WithFile(Rules, rules)
            .WithFile(Handler, Functions)
            .WithFile("App/ui/other/RuleHandler.js", Functions);

        var run = await UpgradeRun.Of(app, new RuleFiles());

        Assert.Equal(rules, run.Text(Rules));
        Assert.True(Has(run, Handler));
        Assert.True(Has(run, "App/ui/other/RuleHandler.js"));
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.ruleFiles").Status);
    }

    [Fact]
    public async Task RuleFilesRespectsBothRuleKindsAcrossLayoutSetsAndReportsOnlyDeletedFiles()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/pages/RuleConfiguration.json", """{"data":{"conditionalRendering":{"hide":{}}}}""")
            .WithFile("App/ui/calc/RuleConfiguration.json", """{"data":{"ruleConnection":{"sum":{}}}}""")
            .WithFile(
                "App/ui/unused/RuleConfiguration.json",
                """{"data":{"ruleConnection":{},"conditionalRendering":{}}}"""
            );

        var run = await UpgradeRun.Of(app, new RuleFiles());

        Assert.True(Has(run, "App/ui/pages/RuleConfiguration.json"));
        Assert.True(Has(run, "App/ui/calc/RuleConfiguration.json"));
        Assert.False(Has(run, "App/ui/unused/RuleConfiguration.json"));
        Assert.Equal(StepStatus.Manual, run.Step("layouts.ruleFiles").Status);
        Assert.Equal(
            [
                "layouts.keptRules App/ui/calc/RuleConfiguration.json",
                "layouts.keptRules App/ui/pages/RuleConfiguration.json",
                "layouts.retiredRules App/ui/unused/RuleConfiguration.json",
            ],
            Found(run).Order(StringComparer.Ordinal)
        );
    }
}
