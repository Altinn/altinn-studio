using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ValidationTriggersTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Theory]
    [InlineData("NavigationButtons", "validateOnNext", "validatePage", "current")]
    [InlineData("NavigationBar", "validateOnForward", "validateAllPages", "all")]
    [InlineData("NavigationButtons", "validateOnNext", "validateCurrentAndPreviousPages", "currentAndPrevious")]
    public async Task ChoosesPageScopeByPriority(string type, string property, string trigger, string scope)
    {
        var text =
            $$$"""{"data":{"layout":[{"id":"n","type":"{{{type}}}","triggers":["validateCurrentAndPreviousPages","{{{trigger}}}"]}]}}""";
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Page, text), new ValidationTriggers());
        Assert.Equal(
            $$$"""{"data":{"layout":[{"id":"n","type":"{{{type}}}","{{{property}}}":{"page":"{{{scope}}}","show":["All"]}}]}}""",
            run.Text(Page)
        );
        Assert.Single(run.Findings);
    }

    [Fact]
    public async Task ConvertsRowValidationAndLeavesUnrecognizedTriggersForCleanup()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[
                  {"id":"a","type":"Group","maxCount":3,"triggers":["validateRow"]},
                  {"id":"b","type":"RepeatingGroup","triggers":["validation"]},
                  {"id":"c","type":"Input","triggers":[],"showValidations":["AllExceptRequired",1]},
                  {"id":"d","type":"Input","showValidations":["All"]},
                  {"id":"e","type":"NavigationButtons","triggers":["other"]}
                ]}}
                """
            );
        var run = await UpgradeRun.Of(app, new RepeatingGroups(), new ValidationTriggers(), new ComponentProperties());
        Assert.Equal(
            """
            {"data":{"layout":[
              {"id":"a","type":"RepeatingGroup","maxCount":3,"validateOnSaveRow":["All"]},
              {"id":"b","type":"RepeatingGroup","validateOnSaveRow":["All"]},
              {"id":"c","type":"Input"},
              {"id":"d","type":"Input","showValidations":["All"]},
              {"id":"e","type":"NavigationButtons"}
            ]}}
            """,
            run.Text(Page)
        );
        Assert.Equal(3, run.Step("layouts.validationTriggers").Findings.Count);
        Assert.Equal("e", Assert.Single(run.Step("layouts.componentProperties").Findings).Evidence[0].Symbol);
    }
}
