using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class MissingSettingsTests
{
    [Fact]
    public async Task OnlyImmediateJsonPagesGoInPathOrderAndExistingSettingsStay()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, "{}")
            .WithFile("App/ui/a/layouts/Z.json", "{}")
            .WithFile("App/ui/a/layouts/A.b.json", "{}")
            .WithFile("App/ui/a/layouts/assets/ignore.json", "{}")
            .WithFile("App/ui/a/layouts/ignore.txt", "")
            .WithFile("App/ui/b/Settings.json", "{ }")
            .WithFile("App/ui/b/layouts/B.json", "{}")
            .WithFile("App/ui/c/layouts/asset.txt", "")
            .WithFile("App/ui/d/file", "x");
        var run = await UpgradeRun.Of(app, new MissingSettings());
        Assert.Equal("{ }", run.Text("App/ui/b/Settings.json"));
        Assert.Contains(
            run.Findings,
            f => f.Code == "layouts.missingPages" && f.Message.Contains("ui/d", StringComparison.Ordinal)
        );
        using var a = JsonDocument.Parse(run.Text("App/ui/a/Settings.json"));
        Assert.Equal(
            ["A.b", "Z"],
            a.RootElement.GetProperty("pages").GetProperty("order").EnumerateArray().Select(p => p.GetString())
        );
        using var c = JsonDocument.Parse(run.Text("App/ui/c/Settings.json"));
        Assert.Empty(c.RootElement.GetProperty("pages").GetProperty("order").EnumerateArray());
    }

    [Fact]
    public async Task MissingMappingFails()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new MissingSettings());
        Assert.Equal(StepStatus.Failed, Assert.Single(run.Steps).Status);
    }
}
