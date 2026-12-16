using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class FrontendAssetsTests
{
    [Fact]
    public async Task ReplacesBundlesAndRemovesOnlyThirdPartyLines()
    {
        const string input = """
            <!-- Third Party CSS -->
            <link href="https://altinncdn.no/toolkits/fortawesome/font.css">
            <!-- Fonts -->
            <link href="https://altinncdn.no/fonts/roboto">
            <link href="custom.css">
              <link href="altinn-app-frontend.css">
            @* <script src="altinn-app-frontend.js"></script>*@
            <script src="altinn-app-frontend.js"></script>
            """;
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Index, input), new FrontendAssets());
        Assert.Equal(
            """
            <link href="custom.css">
              <link rel="stylesheet" type="text/css" href="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.css">
            @* <script src="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js"></script>*@
            <script src="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js"></script>
            """,
            run.Text(AppPaths.Index)
        );
        Assert.Equal(7, run.Findings.Count());
    }

    [Fact]
    public async Task LeavesCanonicalTagsAndUnrelatedLinesAlone()
    {
        const string page =
            "<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js\"></script>\r\n\r\n\r\naltinn-app-frontend.css\r\n";
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Index, page), new FrontendAssets());
        Assert.Empty(run.Findings);
        Assert.Equal(page, run.Text(AppPaths.Index));
    }

    [Fact]
    public async Task MissingIndexFails()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new FrontendAssets());
        Assert.Equal("checkout.missingIndex", Assert.Single(run.Findings).Code);
        Assert.Equal(StepStatus.Failed, Assert.Single(run.Steps).Status);
    }

    [Fact]
    public async Task KeepsAdjacentMarkupAndClosingHtmlComments()
    {
        const string input =
            """<!-- <link href="altinn-app-frontend.css"> --><script src="custom.js"></script><script src="altinn-app-frontend.js"></script></body>""";
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Index, input), new FrontendAssets());
        Assert.Equal(
            """<!-- <link rel="stylesheet" type="text/css" href="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.css"> --><script src="custom.js"></script><script src="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js"></script></body>""",
            run.Text(AppPaths.Index)
        );
    }
}
