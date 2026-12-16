using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class OptionSourcesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    private static Task<UpgradeRun> Upgrade(string component) =>
        UpgradeRun.Of(
            TestApp.Empty().WithFile(Page, """{"data":{"layout":[""" + component + "]}}"),
            new OptionSources()
        );

    [Theory]
    [InlineData(
        """{"id":"a","type":"RadioButtons","optionsId":"yesNo","options":[]}""",
        """{"id":"a","type":"RadioButtons","optionsId":"yesNo"}"""
    )]
    [InlineData(
        """{"id":"a","type":"Dropdown","optionsId":"","options":[{"value":"1","label":"one"}]}""",
        """{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}]}"""
    )]
    [InlineData(
        """{"id":"a","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"},"optionsId":""}""",
        """{"id":"a","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"}}"""
    )]
    [InlineData(
        """{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}],"secure":true}""",
        """{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}]}"""
    )]
    public async Task ASourceThatHeldNothingIsRemovedWithoutAWarning(string before, string after)
    {
        var run = await Upgrade(before);

        Assert.Equal("""{"data":{"layout":[""" + after + "]}}", run.Text(Page));
        var finding = Assert.Single(run.Step("layouts.optionSources").Findings);
        Assert.Equal((FindingKind.Changed, "layouts.unusedOptionSource"), (finding.Kind, finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 1, "a"), finding.Evidence[0]);
    }

    [Fact]
    public async Task ACodeListThatSourceTookThePlaceOfIsRemovedWithAWarning()
    {
        var run = await Upgrade(
            """{"id":"jobs","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"},"optionsId":"jobs","secure":true}"""
        );

        Assert.Equal(
            """{"data":{"layout":[{"id":"jobs","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"}}]}}""",
            run.Text(Page)
        );
        var step = run.Step("layouts.optionSources");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Warning, "layouts.optionSource"), (finding.Kind, finding.Code));
        Assert.Contains("used source", finding.Message, StringComparison.Ordinal);
        Assert.Contains("removed optionsId \"jobs\"", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionsThatAnIdTookThePlaceOfAreRemovedWithAWarning()
    {
        var run = await Upgrade(
            """{"id":"a","type":"Dropdown","optionsId":"list","options":[{"value":"1","label":"one"}]}"""
        );

        Assert.Equal("""{"data":{"layout":[{"id":"a","type":"Dropdown","optionsId":"list"}]}}""", run.Text(Page));
        Assert.Contains(
            "removed options (1 listed)",
            Assert.Single(run.Step("layouts.optionSources").Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"list","secure":true}""")]
    [InlineData("""{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}],"secure":false}""")]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"list","options":null}""")]
    [InlineData("""{"id":"a","type":"Input"}""")]
    [InlineData("""{"id":"a","type":"List","secure":true}""")]
    [InlineData("""{"id":"a","type":"Input","optionsId":"list","options":[{"value":"1"}]}""")]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":7,"options":[]}""")]
    public async Task AComponentWithOneSourceOrWithoutOptionsOrThatCannotBeReadIsLeft(string component)
    {
        var run = await Upgrade(component);

        Assert.Equal("""{"data":{"layout":[""" + component + "]}}", run.Text(Page));
        Assert.Empty(run.Step("layouts.optionSources").Findings);
    }
}
