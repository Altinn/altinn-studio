using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.TestPage;

namespace Studioctl.Tests.Upgrade;

public sealed class SaveWhileTypingTests
{
    [Fact]
    public async Task TrueIsRemovedAndFalseBecomesALongWaitThatAPersonIsToldOf()
    {
        var app = WithPage(
            """
            {
              "data": {
                "layout": [
                  { "id": "on", "type": "Input", "saveWhileTyping": true },
                  { "id": "first", "type": "Input", "saveWhileTyping": false },
                  { "id": "second", "type": "TextArea", "saveWhileTyping": false },
                  { "id": "home", "type": "Address", "saveWhileTyping": 400 },
                  { "id": "pick", "type": "Dropdown", "saveWhileTyping": false }
                ]
              }
            }
            """
        );

        var run = await UpgradeRun.Of(app, new SaveWhileTyping());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  { "id": "on", "type": "Input" },
                  { "id": "first", "type": "Input", "saveWhileTyping": 4000 },
                  { "id": "second", "type": "TextArea", "saveWhileTyping": 4000 },
                  { "id": "home", "type": "Address", "saveWhileTyping": 400 },
                  { "id": "pick", "type": "Dropdown", "saveWhileTyping": false }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        var step = run.Step("layouts.saveWhileTyping");
        Assert.Equal(
            [
                "Changed layouts.saveWhileTypingDefault on",
                "Warning layouts.saveWhileTyping first",
                "Warning layouts.saveWhileTyping second",
            ],
            step.Findings.Select(finding => $"{finding.Kind} {finding.Code} {finding.Evidence[0].Symbol}")
        );
        Assert.Equal(new Evidence(AppPath.Parse(Page), 5, "first"), step.Findings[1].Evidence[0]);
        Assert.Contains("4000 milliseconds", step.Findings[1].Message, StringComparison.Ordinal);
        Assert.Contains("autoSaveBehavior", step.Findings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AComponentThatCannotBeReadIsLeft()
    {
        const string page = """{"data":{"layout":[{"id":"a","type":"Input","saveWhileTyping":"false"}]}}""";
        var app = WithPage(page);

        var run = await UpgradeRun.Of(app, new SaveWhileTyping());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.saveWhileTyping").Findings);
    }
}
