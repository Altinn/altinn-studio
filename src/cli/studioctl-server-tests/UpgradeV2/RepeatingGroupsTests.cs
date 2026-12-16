using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class RepeatingGroupsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Theory]
    [InlineData("""[{"key":"a","value":"1"}]""", """["notEquals", ["dataModel", "a"], "1"]""", "Converted")]
    [InlineData(
        """[{"key":"a","value":"1"},{"key":"b","value":"2"}]""",
        """["or", ["notEquals", ["dataModel", "a"], "1"], ["notEquals", ["dataModel", "b"], "2"]]""",
        "Converted"
    )]
    [InlineData("""[{"key":"a","value":"1"},null]""", """["notEquals", ["dataModel", "a"], "1"]""", "Only part")]
    [InlineData("""[{"key":"a","value":1}]""", null, "none")]
    [InlineData("[]", null, null)]
    [InlineData("false", null, null)]
    public async Task ARowIsHiddenIfAnyConditionFails(string filter, string? expression, string? warning)
    {
        var text = """{"data":{"layout":[{"id":"g","type":"Group","maxCount":2,"edit":{"filter":""" + filter + "}}]}}";
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Page, text), new RepeatingGroups());
        Assert.Equal(
            """{"data":{"layout":[{"id":"g","type":"RepeatingGroup","maxCount":2,"edit":{}"""
                + (expression is null ? "" : ",\"hiddenRow\":" + expression)
                + "}]}}",
            run.Text(Page)
        );
        var warnings = run.Findings.Where(f => f.Kind == FindingKind.Warning);
        if (warning == null)
            Assert.Empty(warnings);
        else
            Assert.Contains(warning, Assert.Single(warnings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingHiddenRowWinsAndNonRepeatingGroupsAreLeftAlone()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"g","type":"Group","maxCount":1.5,"hiddenRow":false,"edit":{"filter":[]}},{"id":"s","type":"Group","maxCount":1}]}}"""
            );
        var run = await UpgradeRun.Of(app, new RepeatingGroups());
        Assert.Equal(
            """{"data":{"layout":[{"id":"g","type":"RepeatingGroup","maxCount":1.5,"hiddenRow":false,"edit":{}},{"id":"s","type":"Group","maxCount":1}]}}""",
            run.Text(Page)
        );
        Assert.Contains(
            "existing hiddenRow",
            Assert.Single(run.Findings, f => f.Kind == FindingKind.Warning).Message,
            StringComparison.Ordinal
        );
    }
}
