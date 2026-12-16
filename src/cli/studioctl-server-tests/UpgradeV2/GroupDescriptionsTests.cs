using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class GroupDescriptionsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task BodySuppliesTheDescriptionAndTitlesStayOnBothKindsOfGroup()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[
                  {"id":"a","type":"Group","textResourceBindings":{"body":"a","description":"old","title":"keep"}},
                  {"id":"b","type":"Group","maxCount":2,"textResourceBindings":{"body":"b","title":"keep"}},
                  {"id":"c","type":"Input","textResourceBindings":{"body":"c"}}
                ]}}
                """
            );
        var run = await UpgradeRun.Of(app, new RepeatingGroups(), new GroupDescriptions());
        Assert.Equal(
            """
            {"data":{"layout":[
              {"id":"a","type":"Group","textResourceBindings":{"description":"a","title":"keep"}},
              {"id":"b","type":"RepeatingGroup","maxCount":2,"textResourceBindings":{"description":"b","title":"keep"}},
              {"id":"c","type":"Input","textResourceBindings":{"body":"c"}}
            ]}}
            """,
            run.Text(Page)
        );
        Assert.Equal(2, run.Step("layouts.groupDescriptions").Findings.Count);
    }
}
