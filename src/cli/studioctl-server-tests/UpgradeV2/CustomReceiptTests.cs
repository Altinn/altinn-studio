using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class CustomReceiptTests
{
    private const string Settings = "App/ui/a/Settings.json";
    private const string Page = "App/ui/a/layouts/Done.json";

    private static TestApp App() =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"a","dataType":"model"}]}""")
            .WithFile(Settings, """{"receiptLayoutName":"Done","pages":{"order":["Done"]}}""")
            .WithFile(Page, "page");

    [Fact]
    public async Task FirstPageMovesAndAdditionalNamesAreRemovedWithAWarning()
    {
        const string second = "App/ui/b/Settings.json";
        var app = App()
            .WithFile(second, """{"receiptLayoutName":"Other"}""")
            .WithFile("App/ui/b/layouts/Other.json", "other");
        var run = await UpgradeRun.Of(app, new CustomReceipt());
        Assert.Equal("""{"pages":{"order":["Done"]}}""", run.Text(Settings));
        Assert.Equal("{}", run.Text(second));
        Assert.Null(run.Result.Find(AppPath.Parse(Page)));
        Assert.Equal("page", run.Text("App/ui/receipt/layouts/Done.json"));
        Assert.Equal("other", run.Text("App/ui/b/layouts/Other.json"));
        Assert.Contains(
            run.Findings,
            f => f.Code == "receipt.additional" && f.Message.Contains(Page, StringComparison.Ordinal)
        );
        using var sets = JsonDocument.Parse(run.Text(AppPaths.LayoutSets));
        var receipt = sets.RootElement.GetProperty("sets")[1];
        Assert.Equal("receipt", receipt.GetProperty("id").GetString());
        Assert.Equal("model", receipt.GetProperty("dataType").GetString());
        Assert.Equal("CustomReceipt", receipt.GetProperty("tasks")[0].GetString());
    }

    [Theory]
    [InlineData("{}", "receipt.missingSets")]
    [InlineData("""{"sets":[]}""", "receipt.missingDataType")]
    [InlineData("""{"sets":[{"id":"a"}]}""", "receipt.missingDataType")]
    public async Task MissingBindingKeepsSettingsAndPage(string mapping, string code)
    {
        var run = await UpgradeRun.Of(App().WithFile(AppPaths.LayoutSets, mapping), new CustomReceipt());
        Assert.Equal(code, Assert.Single(run.Findings).Code);
        Assert.Empty(Assert.Single(run.Steps).ChangedFiles);
    }

    [Fact]
    public async Task MissingPageLeavesNameForManualReview()
    {
        var run = await UpgradeRun.Of(App().WithoutFile(Page), new CustomReceipt());
        Assert.Equal("receipt.missingPage", Assert.Single(run.Findings).Code);
        Assert.Empty(Assert.Single(run.Steps).ChangedFiles);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"receiptLayoutName":""}""")]
    [InlineData("""{"ReceiptLayoutName":"Done"}""")]
    public async Task NoReceiptName(string settings)
    {
        var run = await UpgradeRun.Of(App().WithFile(Settings, settings), new CustomReceipt());
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task ExistingReceiptFolderLeavesEvenOldSettingsAlone()
    {
        var run = await UpgradeRun.Of(App().WithFile("App/ui/receipt/notes.txt", "keep"), new CustomReceipt());
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task WrongTypeWarnsAndLeavesThePageAlone()
    {
        var run = await UpgradeRun.Of(App().WithFile(Settings, """{"receiptLayoutName":42}"""), new CustomReceipt());
        Assert.Equal("receipt.invalidName", Assert.Single(run.Findings).Code);
        Assert.Empty(Assert.Single(run.Steps).ChangedFiles);
    }
}
