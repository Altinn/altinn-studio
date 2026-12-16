using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ApplicationTests
{
    private static async Task<UpgradeStep> Check(string metadata) =>
        (await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Metadata, metadata), new Application())).Step(
            "app.application"
        );

    [Theory]
    [InlineData("""{"id":"ttd/myapp","autoDeleteOnProcessEnd":true,"onProcessEnd":{"confirm":true}}""")]
    [InlineData("""{"id":"ttd/claims--archive","autoDeleteOnProcessEnd":true,"onProcessEnd":{"confirm":true}}""")]
    public async Task HasNothingToSayAboutAnAppThatV9CanRead(string metadata)
    {
        var step = await Check(metadata);

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
    }

    [Theory]
    [InlineData("""{"org":"ttd"}""", "/id", 1)]
    [InlineData("""{"id":"myapp"}""", "/id", 1)]
    [InlineData(
        """
            {"id":"ttd/myapp",
              "autoDeleteOnProcessEnd":"true"}
            """,
        "/autoDeleteOnProcessEnd",
        2
    )]
    [InlineData(
        """
            {"id":"ttd/myapp",
              "onProcessEnd":{"confirm":"yes"}}
            """,
        "/onProcessEnd/confirm",
        2
    )]
    public async Task AnAppThatV9CannotReadIsLeftToAPerson(string metadata, string path, int line)
    {
        var step = await Check(metadata);

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("file.unreadablePart", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal((path, line), (finding.Evidence[0].Symbol, finding.Evidence[0].Line));
    }

    [Fact]
    public async Task HasNothingToSayWithoutApplicationMetadata()
    {
        Assert.Empty((await UpgradeRun.Of(TestApp.Empty(), new Application())).Step("app.application").Findings);
    }
}
