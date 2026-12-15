using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class RestoredApiTests
{
    private static readonly PackageTarget.Available _floor = new(SemanticVersion.Parse("9.0.0-preview.10"));

    [Theory]
    [InlineData("altinn.app.api", "9.0.0-preview.11", "package", true)]
    [InlineData("Altinn.App.Api", "9.0.0-preview.10", "package", true)]
    [InlineData("Altinn.App.Api", "9.0.0-preview.9", "package", false)]
    [InlineData("Altinn.App.Api", "10.0.0", "package", false)]
    [InlineData("Altinn.App.Api", "9.0.0", "project", false)]
    [InlineData("Altinn.App.Core", "9.0.0", "package", false)]
    [InlineData("Altinn.App.Api.Experimental", "9.0.0", "package", false)]
    public void OnlyAnApiPackageWithinTheSelectedMajorProvesTheVersion(
        string id,
        string version,
        string type,
        bool proven
    )
    {
        var targets = JsonSerializer.SerializeToElement(
            new Dictionary<string, object>
            {
                ["net11.0"] = new Dictionary<string, object> { [$"{id}/{version}"] = new { type } },
            }
        );

        Assert.Equal(proven ? version : null, RestoredApi.FromTargets(targets, _floor)?.Version.Value);
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{"Altinn.App.Api/9.1.0":{"type":"package"}}""", false)]
    [InlineData("""{"Altinn.App.Api/9.0.0":{"type":"package"}}""", true)]
    public void AllTargetsMustAgree(string runtimeGraph, bool proven)
    {
        using var targets = JsonDocument.Parse(
            $$$"""
            {
              "net11.0": { "Altinn.App.Api/9.0.0": { "type": "package" } },
              "net11.0/linux-x64": {{{runtimeGraph}}}
            }
            """
        );

        Assert.Equal(proven, RestoredApi.FromTargets(targets.RootElement, _floor) is not null);
    }
}
