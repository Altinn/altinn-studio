using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class NullLayoutPropertiesTests
{
    private const string Page = "App/ui/form/layouts/Page.json";

    [Theory]
    [InlineData(
        "Input",
        """ "hidden":null,"required":null,"textResourceBindings":{"title":"a","description":null}""",
        """ "textResourceBindings":{"title":"a"}"""
    )]
    [InlineData(
        "RadioButtons",
        """ "options":[{"value":null,"label":"none","description":null,"helpText":null}]""",
        """ "options":[{"value":null,"label":"none"}]"""
    )]
    [InlineData("Grid", """ "rows":[{"cells":[null,{"component":null}]}]""", """ "rows":[{"cells":[null,{}]}]""")]
    [InlineData(
        "RepeatingGroup",
        """ "children":[],"rowsAfter":[{"cells":[{"text":null},null]}]""",
        """ "children":[],"rowsAfter":[{"cells":[{},null]}]"""
    )]
    [InlineData(
        "Summary2",
        """ "overrides":[{"componentType":"Input","hidden":true},{"componentId":"a","hidden":null,"emptyFieldText":null},{"pageId":"b","hidden":null}]""",
        """ "overrides":[{"componentType":"Input","hidden":true},{"componentId":"a","hidden":false},{"pageId":"b","hidden":false}]"""
    )]
    [InlineData("Tabs", """ "tabs":[{"id":"a","icon":null,"children":[]}]""", """ "tabs":[{"id":"a","children":[]}]""")]
    [InlineData("Cards", """ "cards":[{"media":null,"children":[]}]""", """ "cards":[{"children":[]}]""")]
    [InlineData(
        "Custom",
        """ "hidden":null,"textResourceBindings":{"title":null},"payload":{"hidden":null},"extra":null""",
        """ "textResourceBindings":{},"payload":{"hidden":null},"extra":null"""
    )]
    [InlineData("Example", """ "items":[[{"value":null}]]""", """ "items":[[{}]]""")]
    public async Task OnlyPropertiesWithoutAValueChange(string type, string before, string after)
    {
        string Layout(string properties) =>
            $$$"""
                {"data":{"hidden":null,"layout":[
                  // Keep the expression and page properties.
                  {"id":"a","type":"Input","hidden":["or",["equals",["component","x"],null],["if",true,true,"else",null]]},
                  {"id":"b","type":"{{{type}}}",{{{properties}}}},
                ]}}
                """;
        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(Page, Layout(before)),
            new LayoutComponents(),
            new NullLayoutProperties()
        );
        Assert.Equal(Layout(after), run.Text(Page));
        var finding = Assert.Single(run.Step("layouts.nullProperties").Findings);
        Assert.Equal("layouts.updated", finding.Code);
        Assert.Equal("b", Assert.Single(finding.Evidence).Symbol);
    }

    [Fact]
    public async Task ARuleCanSetHiddenAfterAnExplicitNullIsRemoved()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[{"id":"answer","type":"RadioButtons","dataModelBindings":{"simpleBinding":"model.answer"},"options":[{"value":"yes"},{"value":"no"}]},{"id":"details","type":"Paragraph","hidden":null}]}}
                """
            )
            .WithFile(
                "App/ui/form/RuleConfiguration.json",
                """
                {"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}
                """
            )
            .WithFile(
                "App/ui/form/RuleHandler.js",
                "var conditionalRuleHandlerObject = { isYes: function (obj) { return obj.value === 'yes'; } };"
            );
        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Code.Analysis, null),
            new LayoutComponents(),
            new NullLayoutProperties(),
            new ConditionalRendering()
        );
        Assert.Empty(run.Step("layouts.components").Findings);
        Assert.Equal(
            "layouts.conditionalConverted",
            Assert.Single(run.Step("layouts.conditionalRendering").Findings).Code
        );
        Assert.Contains("\"hidden\":[", run.Text(Page), StringComparison.Ordinal);
    }
}
