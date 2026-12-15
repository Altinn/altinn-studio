using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class UnreadLayoutPropertiesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";
    private const string Id = "layouts.unreadProperties";

    private static Task<UpgradeRun> Upgrade(string data) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(Page, """{"data":""" + data + "}"), new UnreadLayoutProperties());

    [Fact]
    public async Task AutocompleteIsRemovedFromAComponentWithOptionsAndLeftOnOneThatIsTypedInto()
    {
        var run = await Upgrade(
            """{"layout":[{"id":"country","type":"Dropdown","optionsId":"countries","autocomplete":"country"},{"id":"name","type":"Input","autocomplete":"name"}]}"""
        );

        Assert.Equal(
            """{"data":{"layout":[{"id":"country","type":"Dropdown","optionsId":"countries"},{"id":"name","type":"Input","autocomplete":"name"}]}}""",
            run.Text(Page)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Changed, "layouts.autocomplete"), (finding.Kind, finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 1, "country"), finding.Evidence[0]);
    }

    [Fact]
    public async Task IsCompactIsRemovedFromTheOverridesOfASummaryAndKeptOnTheSummary()
    {
        var run = await Upgrade(
            """{"layout":[{"id":"s","type":"Summary2","isCompact":true,"overrides":[{"componentId":"grid","isCompact":true,"hideEmptyRows":true}]}]}"""
        );

        Assert.Equal(
            """{"data":{"layout":[{"id":"s","type":"Summary2","isCompact":true,"overrides":[{"componentId":"grid","hideEmptyRows":true}]}]}}""",
            run.Text(Page)
        );
        Assert.Equal("layouts.overrideIsCompact", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task WhatOnlyARepeatingGroupHasIsRemovedFromAGroupThatCannotBeHidden()
    {
        var run = await Upgrade(
            """{"layout":[{"id":"g","type":"Group","children":["a"],"hidden":false,"dataModelBindings":{"group":"Items"},"textResourceBindings":{"title":"t","add_button_full":"add"}},{"id":"a","type":"Input"}]}"""
        );

        Assert.Equal(
            """{"data":{"layout":[{"id":"g","type":"Group","children":["a"],"hidden":false,"textResourceBindings":{"title":"t"}},{"id":"a","type":"Input"}]}}""",
            run.Text(Page)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Changed, "layouts.groupProperties"), (finding.Kind, finding.Code));
        Assert.Contains("add_button_full, dataModelBindings", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        """{"hidden":["equals",1,1],"layout":[{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"g","type":"Group","children":[],"hidden":true,"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"outer","type":"Group","hidden":true,"children":["g"]},{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"outer","type":"Group","hidden":true,"children":["x"]},{"id":"x","type":"Group","children":["1:g"]},{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"t","type":"Tabs","hidden":true,"tabs":[{"id":"t1","title":"x","children":["g"]}]},{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"c","type":"Cards","hidden":true,"cards":[{"children":["g"]}]},{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"grid","type":"Grid","hidden":true,"rows":[{"cells":[{"component":"g"}]}]},{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    [InlineData(
        """{"layout":[{"id":"x","type":"Input","hidden":7,"hidden":8},{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}"""
    )]
    public async Task TheBindingsOfAGroupThatCanBeHiddenAreLeftWithAWarning(string data)
    {
        var run = await Upgrade(data);

        Assert.Equal("""{"data":""" + data + "}", run.Text(Page));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Warning, "layouts.groupDataModelBindings"), (finding.Kind, finding.Code));
        Assert.Contains("'g'", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        """{"id":"g","type":"Group","maxCount":5,"children":[],"dataModelBindings":{"group":"Items"},"textResourceBindings":{"add_button_full":"add"}}"""
    )]
    [InlineData("""{"id":"g","type":"Group","maxCount":0,"children":[],"dataModelBindings":{"group":"Items"}}""")]
    [InlineData("""{"id":"d","type":"Dropdown","autocomplete":"x","autocomplete":"y"}""")]
    [InlineData("""{"id":"d","type":"Group","children":"a","dataModelBindings":{"group":"Items"}}""")]
    [InlineData("""{"id":"name","type":"Input","autocomplete":"name"}""")]
    public async Task AGroupThatRepeatsAComponentThatTakesItAndOneThatCannotBeReadAreLeft(string component)
    {
        var run = await Upgrade("""{"layout":[""" + component + "]}");

        Assert.Equal("""{"data":{"layout":[""" + component + "]}}", run.Text(Page));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task APageThatDoesNotSayOnceWhetherItIsHiddenIsReportedByTheCheck()
    {
        const string data =
            """{"hidden":true,"hidden":false,"layout":[{"id":"g","type":"Group","children":[],"dataModelBindings":{"group":"Items"}}]}""";

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(Page, """{"data":""" + data + "}"),
            new LayoutComponents(),
            new UnreadLayoutProperties()
        );

        Assert.Equal("""{"data":""" + data + "}", run.Text(Page));
        Assert.Equal("layouts.groupDataModelBindings", Assert.Single(run.Step(Id).Findings).Code);
        var finding = Assert.Single(run.Step("layouts.components").Findings);
        Assert.Contains("/data/hidden", finding.Message, StringComparison.Ordinal);
    }
}
