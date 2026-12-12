using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LayoutRenderingTests
{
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
