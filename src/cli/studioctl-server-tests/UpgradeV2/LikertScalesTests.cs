using System.Text.Json.Nodes;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class LikertScalesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task AnEarlierAnswerSuppliesTheScaleBeforeRepeatingGroupsAndValidation()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[
                  {"id":"answer","type":"Likert","dataModelBindings":{"simpleBinding":"q.value"},"textResourceBindings":{"title":"label"},"optionsId":"scale","required":true,"triggers":["validation"]},
                  {"id":"questions","type":"Group","maxCount":3,"edit":{"mode":"likert","filter":[1]},"children":["answer"],"dataModelBindings":{"group":"q"},"optionsId":"old"},
                  {"id":"kept","type":"Likert","dataModelBindings":{"answer":"x"}}
                ]}}
                """
            );
        var merged = await UpgradeRun.Of(app, new LikertScales());
        Assert.Equal(2, merged.Findings.Count());
        Assert.Contains("\"triggers\"", merged.Text(Page));
        var run = await UpgradeRun.Of(
            app,
            new LikertScales(),
            new RepeatingGroups(),
            new ValidationTriggers(),
            new ComponentProperties()
        );
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse(
                    """
                    {"data":{"layout":[
                      {"id":"questions","type":"Likert","dataModelBindings":{"questions":"q","answer":"q.value"},"textResourceBindings":{"questions":"label"},"filter":[1],"optionsId":"scale","required":true},
                      {"id":"kept","type":"Likert","dataModelBindings":{"answer":"x"}}
                    ]}}
                    """
                ),
                JsonNode.Parse(run.Text(Page))
            ),
            run.Text(Page)
        );
        Assert.Empty(run.Step("layouts.repeatingGroups").Findings);
    }

    [Theory]
    [InlineData("""{}""", "dataModelBindings.group")]
    [InlineData("""{"dataModelBindings":{"group":"q"},"children":[]}""", "single component id")]
    [InlineData("""{"dataModelBindings":{"group":"q"},"children":["absent"]}""", "Could not find")]
    [InlineData("""{"dataModelBindings":{"group":"q"},"children":["child"]}""", "simpleBinding")]
    public async Task IncompleteScaleWarnsAndLeavesTheGroup(string properties, string reason)
    {
        var text =
            """{"data":{"layout":[{"id":"child","type":"Input"},{"id":"g","type":"Group","maxCount":2,"edit":{"mode":"likert"}"""
            + (properties == "{}" ? "}" : "," + properties[1..])
            + "]}}";
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Page, text), new LikertScales());
        Assert.Equal(text, run.Text(Page));
        var warning = Assert.Single(run.Findings);
        Assert.Equal(FindingKind.Warning, warning.Kind);
        Assert.Contains(reason, warning.Message, StringComparison.Ordinal);
    }
}
