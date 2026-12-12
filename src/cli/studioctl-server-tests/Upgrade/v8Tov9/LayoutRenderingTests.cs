using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LayoutRenderingTests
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
    public void PendingRulePresentationPreservesOtherDecisionsAndPageOrder()
    {
        const string marked = "App/ui/set/layouts/Marked.json";
        var rule = UpgradeFinding.Manual(
            "layouts.conditionalTargets",
            new ConditionalTargets(
                "first",
                [new InjectionResult("a", InjectionStatus.PendingConversion, marked)],
                null
            ),
            "set"
        );
        var before = UpgradeFinding.Manual("layouts.conditionalHandler", subject: "before");
        var after = UpgradeFinding.Manual("layouts.conditionalDirectory", subject: "after");
        var other = UpgradeFinding.Manual("layouts.pending", subject: "App/ui/other/layouts/Unknown.json");
        var unreadable = UpgradeFinding.Manual(
            "layouts.unreadable",
            new LayoutJsonFailure("invalid", null),
            "unreadable.json"
        );
        var set = UpgradeFinding.Manual("layouts.conditionalPending", subject: "set");
        var page = UpgradeFinding.Manual("layouts.pending", subject: marked);

        var expected = UpgradePresentation.RenderFindings([before, set, after, other, page, unreadable]);
        var rendered = UpgradePresentation.RenderFindings([before, rule, after, other, unreadable]);

        Assert.Equal(expected, rendered);
    }

    [Fact]
    public void UnreadablePageReportsTheSkippedConversionEvenWhenAnotherRuleCanUpdateItsSchema()
    {
        var finding = UpgradeFinding.Manual(
            "layouts.unreadable",
            new LayoutJsonFailure("Duplicate property", null),
            "Page.json"
        );

        var message = Assert.Single(UpgradePresentation.Messages(finding));

        Assert.Equal(UpgradeMessageStatus.Todo, message.Status);
        Assert.Equal(
            "Skipped component conversion in Page.json. Fix the layout and rerun the upgrade. Duplicate property",
            message.Text
        );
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
