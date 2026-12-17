using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.TestPage;

namespace Studioctl.Tests.Upgrade;

public sealed class InvalidValidationsTests
{
    [Fact]
    public async Task EveryListThatShowsTheValidationsOfTheSchemaShowsInvalidInputAfterThem()
    {
        var app = WithPage(
            """
            {
              "data": {
                "validationOnNavigation": { "page": "current", "show": ["Required", "Schema"] },
                "layout": [
                  { "id": "input", "type": "Input", "showValidations": ["Schema", "Required"] },
                  { "id": "group", "type": "RepeatingGroup", "showValidations": ["Schema"], "validateOnSaveRow": ["Schema"] },
                  { "id": "buttons", "type": "NavigationButtons", "validateOnNext": { "page": "current", "show": ["Schema"] }, "validateOnPrevious": { "show": ["Schema"] } },
                  { "id": "bar", "type": "NavigationBar", "validateOnForward": { "show": ["Schema"] }, "validateOnBackward": { "show": ["Schema"] } },
                  { "id": "custom", "type": "CustomButton", "actions": [{ "id": "nextPage", "type": "ClientAction", "validation": { "show": ["Schema"] } }] }
                ]
              }
            }
            """
        );

        var run = await UpgradeRun.Of(app, new InvalidValidations());

        Assert.Equal(
            """
            {
              "data": {
                "validationOnNavigation": { "page": "current", "show": ["Required", "Schema", "Invalid"] },
                "layout": [
                  { "id": "input", "type": "Input", "showValidations": ["Schema", "Invalid", "Required"] },
                  { "id": "group", "type": "RepeatingGroup", "showValidations": ["Schema", "Invalid"], "validateOnSaveRow": ["Schema", "Invalid"] },
                  { "id": "buttons", "type": "NavigationButtons", "validateOnNext": { "page": "current", "show": ["Schema", "Invalid"] }, "validateOnPrevious": { "show": ["Schema", "Invalid"] } },
                  { "id": "bar", "type": "NavigationBar", "validateOnForward": { "show": ["Schema", "Invalid"] }, "validateOnBackward": { "show": ["Schema", "Invalid"] } },
                  { "id": "custom", "type": "CustomButton", "actions": [{ "id": "nextPage", "type": "ClientAction", "validation": { "show": ["Schema", "Invalid"] } }] }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        var step = run.Step("layouts.invalidValidations");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            ["", "input", "group", "group", "buttons", "buttons", "bar", "bar", "custom"],
            step.Findings.Select(finding => finding.Evidence[0].Symbol)
        );
        Assert.All(step.Findings, finding => Assert.Equal("validation.addedInvalid", finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 3, ""), step.Findings[0].Evidence[0]);
        Assert.Contains("validateOnSaveRow of 'group'", step.Findings[3].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListsWithoutTheSchemaOrWithInvalidAndListsTheAppFrontendDoesNotReadAreLeft()
    {
        const string page = """
            {"data":{"layout":[
              {"id":"a","type":"Input","showValidations":["Schema","Invalid"]},
              {"id":"b","type":"Input","showValidations":["All"]},
              {"id":"c","type":"RepeatingGroup","validateOnSaveRow":[]},
              {"id":"d","type":"Input","validateOnSaveRow":["Schema"],"validateOnNext":{"show":["Schema"]}},
              {"id":"e","type":"Group","validateOnSaveRow":["Schema"]},
              {"id":"f","type":"Input","options":["Schema"],"show":["Schema"],"ShowValidations":["Schema"]},
              {"id":"g","type":"Input","grid":{"showValidations":["Schema"]}}
            ]}}
            """;
        var app = WithPage(page);

        var run = await UpgradeRun.Of(app, new InvalidValidations());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.invalidValidations").Findings);
    }

    [Fact]
    public async Task AComponentThatCannotBeReadIsLeftAndTheOthersAreNot()
    {
        var app = WithPage(
            """{"data":{"layout":[{"id":"a","type":"Input","showValidations":"Schema"},{"id":"b","type":"Input","showValidations":["Schema"]}]}}"""
        );

        var run = await UpgradeRun.Of(app, new InvalidValidations());

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Input","showValidations":"Schema"},{"id":"b","type":"Input","showValidations":["Schema", "Invalid"]}]}}""",
            run.Text(Page)
        );
    }

    [Fact]
    public async Task CommentsAndTrailingCommasStay()
    {
        var app = WithPage(
            "{\r\n\t// Validation\r\n\t\"data\": {\"layout\": [{\"id\": \"a\", \"type\": \"Input\", \"title\": \"Bøker\", \"showValidations\": [\"Schema\",],},],},\r\n}\r\n"
        );

        var run = await UpgradeRun.Of(app, new InvalidValidations());

        Assert.Equal(
            "{\r\n\t// Validation\r\n\t\"data\": {\"layout\": [{\"id\": \"a\", \"type\": \"Input\", \"title\": \"Bøker\", \"showValidations\": [\"Schema\", \"Invalid\"],},],},\r\n}\r\n",
            run.Text(Page)
        );
    }
}
