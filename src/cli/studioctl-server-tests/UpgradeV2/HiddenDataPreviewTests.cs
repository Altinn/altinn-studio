using System.Text.Json.Nodes;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class HiddenDataPreviewTests
{
    private const string Settings = "App/appsettings.json";
    private const string Local = "App/appsettings.Local.json";

    private static Task<UpgradeRun> Run(string json) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(Settings, json), new HiddenDataPreview());

    [Fact]
    public async Task EachSettingsFileKeepsItsOwnValue()
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, """{"AppSettings":{"RemoveHiddenDataPreview":true}}""")
            .WithFile(Local, """{"AppSettings":{"RemoveHiddenDataPreview":false,}}""");
        var run = await UpgradeRun.Of(app, new HiddenDataPreview());
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse("""{"AppSettings":{"RemoveHiddenData":true,"RequiredValidation":true}}"""),
                JsonNode.Parse(run.Text(Settings))
            )
        );
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse("""{"AppSettings":{"RemoveHiddenData":false,"RequiredValidation":false}}"""),
                JsonNode.Parse(run.Text(Local), documentOptions: new() { AllowTrailingCommas = true })
            )
        );
        Assert.Equal(6, run.Findings.Count());
        Assert.All(run.Findings, f => Assert.Equal(FindingKind.Changed, f.Kind));
    }

    [Theory]
    [InlineData("RemoveHiddenData", "RequiredValidation")]
    [InlineData("RequiredValidation", "RemoveHiddenData")]
    public async Task KeepsAnExistingSettingAndWarnsWithTheProposedValue(string kept, string added)
    {
        var run = await Run($$$"""{"AppSettings":{"RemoveHiddenDataPreview":true,"{{{kept}}}":false}}""");
        var settings = JsonNode.Parse(run.Text(Settings))?["AppSettings"]?.AsObject();
        Assert.NotNull(settings);
        Assert.False(settings.ContainsKey("RemoveHiddenDataPreview"));
        Assert.False(settings[kept]?.GetValue<bool>());
        Assert.True(settings[added]?.GetValue<bool>());
        var warning = Assert.Single(run.Findings, f => f.Kind == FindingKind.Warning);
        Assert.Contains(kept, warning.Message);
        Assert.Contains("True", warning.Message);
        Assert.Equal(Settings, Assert.Single(warning.Evidence).Path.Value);
    }

    [Fact]
    public async Task WarnsForBothExistingKeysEvenWhenNullOrEqual()
    {
        var run = await Run(
            """{"AppSettings":{"RemoveHiddenDataPreview":false,"RemoveHiddenData":false,"RequiredValidation":null}}"""
        );
        Assert.DoesNotContain("Preview", run.Text(Settings));
        Assert.Equal(2, run.Findings.Count(f => f.Kind == FindingKind.Warning));
    }

    [Theory]
    [InlineData("""{"AppSettings":{"RemoveHiddenDataPreview":"true"}}""", true)]
    [InlineData("""{"AppSettings":{"RemoveHiddenDataPreview":1}}""", true)]
    [InlineData("""{"AppSettings":{"RemoveHiddenDataPreview":null}}""", false)]
    [InlineData("""{"AppSettings":{"RemoveHiddenData":true,"RequiredValidation":true}}""", false)]
    [InlineData("""{"RemoveHiddenDataPreview":true}""", false)]
    [InlineData("""{"AppSettings:RemoveHiddenDataPreview":true}""", false)]
    [InlineData("""{"appsettings":{"RemoveHiddenDataPreview":true}}""", false)]
    public async Task LeavesOtherValuesAndOtherLocationsAlone(string json, bool warn)
    {
        var run = await Run(json);
        Assert.Equal(json, run.Text(Settings));
        if (warn)
            Assert.Equal(FindingKind.Warning, Assert.Single(run.Findings).Kind);
        else
            Assert.Empty(run.Findings);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("""{"AppSettings":{"RemoveHiddenDataPreview":true,"RemoveHiddenDataPreview":false}}""")]
    public async Task AnUnreadableFileBlocksTheSet(string json)
    {
        var run = await Run(json);
        Assert.Equal(StepStatus.Blocked, run.Step("app.settings").Status);
        Assert.Equal(json, run.Text(Settings));
    }

    [Fact]
    public async Task ASettingWithAnUnexpectedShapeIsStillAConflict()
    {
        var run = await Run("""{"AppSettings":{"RemoveHiddenDataPreview":true,"RequiredValidation":[]}}""");
        Assert.Contains("\"RequiredValidation\":[]", run.Text(Settings));
        Assert.Equal("settings.alreadySet", Assert.Single(run.Findings, f => f.Kind == FindingKind.Warning).Code);
    }
}
