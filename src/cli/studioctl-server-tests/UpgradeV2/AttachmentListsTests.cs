using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AttachmentListsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task IncludesThePdfOnceAndDefaultsOnlyEmptySelectionsToTheCurrentTask()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[
                  {"id":"a","type":"AttachmentList","includePDF":true,"dataTypeIds":["file"]},
                  {"id":"b","type":"AttachmentList","includePDF":true},
                  {"id":"c","type":"AttachmentList","includePDF":false,"dataTypeIds":[]},
                  {"id":"d","type":"AttachmentList","includePDF":true,"dataTypeIds":["ref-data-as-pdf"]},
                  {"id":"e","type":"AttachmentList","dataTypeIds":["file"]},
                  {"id":"f","type":"AttachmentList"}
                ]}}
                """
            );
        var run = await UpgradeRun.Of(app, new AttachmentLists());
        Assert.Equal(
            """
            {"data":{"layout":[
              {"id":"a","type":"AttachmentList","dataTypeIds":["file","ref-data-as-pdf"]},
              {"id":"b","type":"AttachmentList","dataTypeIds":["ref-data-as-pdf"]},
              {"id":"c","type":"AttachmentList","dataTypeIds":["current-task"]},
              {"id":"d","type":"AttachmentList","dataTypeIds":["ref-data-as-pdf"]},
              {"id":"e","type":"AttachmentList","dataTypeIds":["file"]},
              {"id":"f","type":"AttachmentList","dataTypeIds":["current-task"]}
            ]}}
            """,
            run.Text(Page)
        );
        Assert.Equal(5, run.Findings.Count());
    }
}
