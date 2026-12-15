using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class FileUploadsWithTagsTests
{
    private const string Page = "App/ui/form/layouts/Attachments.json";

    [Fact]
    public async Task AFileUploadWithTagsBecomesAFileUploadThatKeepsItsTags()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      // the tags come from options
                      { "id": "attachment", "type": "FileUploadWithTag", "optionsId": "tags" },
                      { "id": "plain", "type": "FileUpload" },
                      { "id": "name", "type": "Input", "settings": { "type": "FileUploadWithTag" } }
                    ]
                  }
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{"type":"FileUploadWithTag"}""");

        var run = await UpgradeRun.Of(app, new FileUploadsWithTags());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  // the tags come from options
                  { "id": "attachment", "type": "FileUpload", "optionsId": "tags" },
                  { "id": "plain", "type": "FileUpload" },
                  { "id": "name", "type": "Input", "settings": { "type": "FileUploadWithTag" } }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        Assert.Equal("""{"type":"FileUploadWithTag"}""", run.Text("App/ui/form/Settings.json"));
        var step = run.Step("layouts.fileUploadsWithTags");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.fileUploadType", finding.Code);
        Assert.Equal(new Evidence(AppPath.Parse(Page), 5, "attachment"), finding.Evidence[0]);
    }

    [Fact]
    public async Task AComponentThatCannotBeReadIsLeft()
    {
        const string page =
            """{"data":{"layout":[{"type":"FileUploadWithTag"},{"id":"a","id":"b","type":"FileUploadWithTag"}]}}""";
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new FileUploadsWithTags());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.fileUploadsWithTags").Findings);
    }
}
