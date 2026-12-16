using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class ManualRuleMarkerTests
{
    [Fact]
    public void AppSourceRetainsTheOriginalRuleAndItsManualMarker()
    {
        var component = new JsonObject();
        ManualRuleMarker.AttachSource(component, "{}", "obj => obj.a");
        Assert.Equal(
            "Rule config: {} | Original JS function: obj => obj.a",
            component["_conversionFailureInfo"]?.GetValue<string>()
        );
        var value = ManualRuleMarker.Placeholder("rule-1").ToJsonString();
        Assert.Equal("\"__MANUAL_CONVERSION_REQUIRED_rule-1__\"", value);
        const string comment = """
              /* TODO: MANUAL CONVERSION REQUIRED for legacy rule 'rule-1'.
                 Use _conversionFailureInfo above to finish the conversion, then remove it.
                 Replace MANUAL_CONVERSION_REQUIRED with a valid hidden expression.
                 Remove this rule from RuleConfiguration.json before rerunning the upgrade.
              */
            """;
        var property = ManualRuleMarker.Render("  \"hidden\": " + value + ",");
        var operand = ManualRuleMarker.Render("  " + value);
        Assert.Equal(comment + "\n  \"hidden\": MANUAL_CONVERSION_REQUIRED,", property);
        Assert.Equal(comment + "\n  MANUAL_CONVERSION_REQUIRED", operand);
        Assert.True(ManualRuleMarker.IsPresent(property));
        Assert.True(ManualRuleMarker.IsPresent(operand));
    }

    [Fact]
    public void MarkerInspectionReadsEscapedIdsAndRejectsIncompletePages()
    {
        const string rule = "ø 'quoted' \"line\"\nsecond";
        var placeholder = ManualRuleMarker.Placeholder(rule).ToJsonString();
        var json = $$"""
            {
              "data": {
                "layout": [{
                  "id": "component",
                  "hidden": {{placeholder}}
                }]
              }
            }
            """;
        var source = ManualRuleMarker.Render(json).ReplaceLineEndings("\r\n");

        var page = ManualRuleMarker.Inspect(source);

        Assert.NotNull(page);
        Assert.Equal("component", Assert.Single(page.Components));
        Assert.Equal((rule, "component"), Assert.Single(page.Markers));
        Assert.Null(ManualRuleMarker.Inspect(source + "}"));
        Assert.Null(ManualRuleMarker.Inspect(source.Replace("*/", "", StringComparison.Ordinal)));
        Assert.Null(ManualRuleMarker.Inspect("/* MANUAL CONVERSION REQUIRED */ {}"));
    }

    [Fact]
    public async Task PendingRulePresentationPreservesOtherDecisionsAndPageOrder()
    {
        using var app = new TempAppFolder();
        static string MarkedPage(string componentId, string ruleId) =>
            ManualRuleMarker.Render(
                $$"""
                {
                  "data": {
                    "layout": [{
                      "id": "{{componentId}}",
                      "hidden": {{ManualRuleMarker.Placeholder(ruleId).ToJsonString()}}
                    }]
                  }
                }
                """
            );

        app.Write(
            "ui/a-before/RuleConfiguration.json",
            """{"data":{"conditionalRendering":{"r":{"selectedFields":{"f":"x"}}}}}"""
        );
        app.Write(
            "ui/b-set/RuleConfiguration.json",
            """{"data":{"conditionalRendering":{"first":{"selectedFields":{"f":"a"}}}}}"""
        );
        app.Write("ui/b-set/RuleHandler.js", "var conditionalRuleHandlerObject = {};");
        app.Write("ui/b-set/layouts/Marked.json", MarkedPage("a", "first"));
        app.Write(
            "ui/c-after/RuleConfiguration.json",
            """{"data":{"conditionalRendering":{"r":{"selectedFields":{"f":"x"}}}}}"""
        );
        app.Write("ui/c-after/RuleHandler.js", "var conditionalRuleHandlerObject = {};");
        app.Write("ui/d-other/layouts/Unknown.json", MarkedPage("b", "other"));
        app.Write("ui/e-bad/layouts/Unreadable.json", "{");

        var rule = new LayoutMigrations(app.Root).Rules().Single(r => r.Id == "layouts.documents");
        var result = await rule.Execute(app.Context);
        var decisions = result
            .Findings.Where(finding =>
                finding.Code
                    is "layouts.conditionalHandler"
                        or "layouts.conditionalPending"
                        or "layouts.conditionalDirectory"
                        or "layouts.pending"
                        or "layouts.unreadable"
            )
            .ToArray();

        // The rule checks only warn: the marker and the unreadable page are what needs work.
        Assert.Equal(
            [
                ("layouts.conditionalHandler", UpgradeFindingKind.Warning),
                ("layouts.conditionalPending", UpgradeFindingKind.Warning),
                ("layouts.conditionalDirectory", UpgradeFindingKind.Warning),
                ("layouts.pending", UpgradeFindingKind.Manual),
                ("layouts.pending", UpgradeFindingKind.Manual),
                ("layouts.unreadable", UpgradeFindingKind.Manual),
            ],
            decisions.Select(finding => (finding.Code, finding.Kind))
        );
        Assert.Equal(
            [
                "App/ui/a-before/RuleConfiguration.json",
                "App/ui/b-set/RuleConfiguration.json",
                "App/ui/c-after/RuleConfiguration.json",
                "App/ui/b-set/layouts/Marked.json",
                "App/ui/d-other/layouts/Unknown.json",
                "App/ui/e-bad/layouts/Unreadable.json",
            ],
            decisions.Select(finding => finding.Evidence[0].Path)
        );
        Assert.Equal(
            ["App/ui/b-set/RuleConfiguration.json", "App/ui/b-set/layouts/Marked.json"],
            decisions[1].Evidence.Select(site => site.Path)
        );
    }

    [Fact]
    public async Task UnreadablePageReportsTheSkippedConversionAsTodo()
    {
        using var app = new TempAppFolder();
        app.Write("ui/Task_1/layouts/Page.json", """{"data":{"layout":[{"id":"a","id":"b"}]}}""");

        var rule = new LayoutMigrations(app.Root).Rules().Single(r => r.Id == "layouts.documents");
        var result = await rule.Execute(app.Context);

        Assert.Equal(MigrationStatus.Manual, result.Status);
        var finding = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("layouts.unreadable", finding.Code);
        Assert.Equal("App/ui/Task_1/layouts/Page.json", Assert.Single(finding.Evidence).Path);
    }

    [Fact]
    public async Task OptionalIndicatorCleanupSkipsOnlyThePageNeedingManualConversionOnBothRuns()
    {
        using var app = new TempAppFolder();
        const string broken = "ui/form/layouts/Broken.json";
        const string valid = "ui/form/layouts/Valid.json";
        var path = app.Write(broken, """{"data":{"layout":[{"id":"a","labelSettings":{"optionalIndicator":true}}]}}""");
        app.Write(valid, """{"data":{"layout":[{"id":"b","labelSettings":{"optionalIndicator":true}}]}}""");

        var first = await app.ApplyLayouts(workspace =>
        {
            var directory = Path.GetDirectoryName(path);
            Assert.NotNull(directory);
            var layouts = new LayoutFileManager(workspace, directory);
            var injector = new ComponentHiddenExpressionInjector(layouts);
            injector.InjectHiddenExpression(
                "a",
                ConversionResult.Failed(
                    new ConditionalFailure.Expression(ConditionalExpressionIssue.FunctionMissing, "test")
                ),
                "rule"
            );
            return OptionalIndicatorLayoutMigration.Apply(workspace);
        });

        Assert.Equal(path, Assert.Single(first.SkippedFiles));
        Assert.Equal(1, first.Changes);
        Assert.DoesNotContain("optionalIndicator", app.Read(valid));
        var manual = app.Read(broken);
        Assert.Contains("MANUAL CONVERSION REQUIRED", manual);
        Assert.Contains("optionalIndicator", manual);

        var second = await app.ApplyLayouts(OptionalIndicatorLayoutMigration.Apply);
        Assert.Equal(path, Assert.Single(second.SkippedFiles));
        Assert.Equal(0, second.Changes);
        Assert.Equal(manual, app.Read(broken));
    }
}
