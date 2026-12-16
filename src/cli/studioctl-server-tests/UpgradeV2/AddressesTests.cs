using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AddressesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task RenamesOnlyTheFirstComponentWithEachIdBeforeSavingAndValidation()
    {
        const string text =
            """{"data":{"layout":[{"type":"AddressComponent","id":"a","saveWhileTyping":true,"triggers":[],"required":true},{"id":"a","type":"AddressComponent"},{"id":"b","type":"Input"}]}}""";
        var app = TestApp
            .Empty()
            .WithFile(Page, text)
            .WithFile("App/ui/layouts/Flat.json", text)
            .WithFile("App/ui/a/b/layouts/Page.json", text);
        var run = await UpgradeRun.Of(
            app,
            new Addresses(),
            new TypingDelay(),
            new ValidationTriggers(),
            new ComponentProperties()
        );
        Assert.Equal(
            """{"data":{"layout":[{"type":"Address","id":"a","required":true},{"id":"a","type":"AddressComponent"},{"id":"b","type":"Input"}]}}""",
            run.Text(Page)
        );
        Assert.Equal(text, run.Text("App/ui/layouts/Flat.json"));
        Assert.Equal(text, run.Text("App/ui/a/b/layouts/Page.json"));
        Assert.Single(run.Findings, f => f.Code == "layouts.invalidComponent");
        Assert.Equal("a", Assert.Single(run.Findings, f => f.Code == "layouts.addresses").Evidence[0].Symbol);
    }

    [Theory]
    [InlineData("""{}""", "/data")]
    [InlineData("""{"data":{}}""", "/data/layout")]
    [InlineData("""{"data":{"layout":[null]}}""", "/data/layout/0")]
    [InlineData("""{"data":{"layout":[{"id":1}]}}""", "/data/layout/0/id")]
    [InlineData("""{"data":{"layout":[{"id":"a"}]}}""", "/data/layout/0/type")]
    [InlineData("""{"data":{"layout":[{"id":"a","type":"Input","type":"AddressComponent"}]}}""", "/data/layout/0/type")]
    public async Task WarnsOnceAndSkipsUnreadableParts(string text, string path)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Page, text), new Addresses(), new Groups());
        Assert.Equal(text, run.Text(Page));
        var warning = Assert.Single(run.Findings);
        Assert.Equal(FindingKind.Warning, warning.Kind);
        Assert.Equal(path, warning.Evidence[0].Symbol);
    }

    [Fact]
    public async Task AnUnreadablePageBlocksAllPages()
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Page, "{"), new Addresses(), new Groups());
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.addresses").Status);
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.groups").Status);
    }
}
