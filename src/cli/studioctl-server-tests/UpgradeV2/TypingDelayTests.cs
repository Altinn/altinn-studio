using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class TypingDelayTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task RemovesTrueWithoutWarningAndLeavesNumericDelaysAndOtherTypesAlone()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"on","type":"Input","saveWhileTyping":true},{"id":"t","type":"TextArea","saveWhileTyping":250},{"id":"other","type":"Custom","saveWhileTyping":true}]}}"""
            );
        var run = await UpgradeRun.Of(app, new TypingDelay());
        Assert.Equal(
            """{"data":{"layout":[{"id":"on","type":"Input"},{"id":"t","type":"TextArea","saveWhileTyping":250},{"id":"other","type":"Custom","saveWhileTyping":true}]}}""",
            run.Text(Page)
        );
        Assert.Equal(FindingKind.Changed, Assert.Single(run.Findings).Kind);
    }

    [Fact]
    public async Task ReplacesFalseWithLongTimeoutAndWarnsOnceAcrossPages()
    {
        const string other = "App/ui/other/layouts/End.json";
        var app = TestApp
            .Empty()
            .WithFile(Page, """{"data":{"layout":[{"id":"first","type":"Input","saveWhileTyping":false}]}}""")
            .WithFile(other, """{"data":{"layout":[{"id":"second","type":"Address","saveWhileTyping":false}]}}""");
        var run = await UpgradeRun.Of(app, new TypingDelay());
        Assert.Equal("""{"data":{"layout":[{"id":"first","type":"Input","saveWhileTyping":4000}]}}""", run.Text(Page));
        Assert.Equal(
            """{"data":{"layout":[{"id":"second","type":"Address","saveWhileTyping":4000}]}}""",
            run.Text(other)
        );
        var warning = Assert.Single(run.Findings, f => f.Kind == FindingKind.Warning);
        Assert.Contains("Input 'first', Address 'second'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("onChangePage", warning.Message, StringComparison.Ordinal);
        Assert.Equal([Page, other], warning.Evidence.Select(e => e.Path.Value));
    }
}
