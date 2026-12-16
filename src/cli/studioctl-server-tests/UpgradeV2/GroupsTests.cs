using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class GroupsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task IndentationTakesPrecedenceOverPanelAndOnlySingleGroupsLoseTheirLimit()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[
                  {"id":"a","type":"Group","maxCount":1,"panel":{}},
                  {"id":"b","type":"Group","panel":{},"showGroupingIndicator":true},
                  {"id":"c","type":"Group","showGroupingIndicator":false},
                  {"id":"d","type":"Group","maxCount":2},
                  {"id":"e","type":"Group","maxCount":"1"}
                ]}}
                """
            );
        var run = await UpgradeRun.Of(app, new Groups());
        Assert.Equal(
            """
            {"data":{"layout":[
              {"id":"a","type":"Group","groupingIndicator":"panel"},
              {"id":"b","type":"Group","groupingIndicator":"indented"},
              {"id":"c","type":"Group"},
              {"id":"d","type":"Group","maxCount":2},
              {"id":"e","type":"Group","maxCount":"1"}
            ]}}
            """,
            run.Text(Page)
        );
        Assert.Equal(3, run.Findings.Count());
    }

    [Fact]
    public async Task RemovesAnUnsupportedPanelAndKeepsItsChildren()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"p","type":"Group","panel":{"groupReference":"g"},"children":["child"]},{"id":"child","type":"Input"}]}}"""
            );
        var run = await UpgradeRun.Of(app, new Groups());
        Assert.Equal("""{"data":{"layout":[{"id":"child","type":"Input"}]}}""", run.Text(Page));
        Assert.Equal("layouts.groupReference", Assert.Single(run.Findings, f => f.Kind == FindingKind.Warning).Code);
    }
}
