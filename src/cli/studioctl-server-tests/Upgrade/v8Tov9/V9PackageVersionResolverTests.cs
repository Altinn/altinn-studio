using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class V9PackageVersionResolverTests
{
    [Fact]
    public void ResolveLatestTargetVersion_PrefersLatestStableVersion()
    {
        string[] apiVersions = ["9.0.0", "9.0.1", "9.1.0-preview.1"];
        string[] coreVersions = ["9.0.0", "9.0.1", "9.1.0-preview.1"];

        var version = V9PackageVersionResolver.Resolve(apiVersions, coreVersions, 9, "9.0.0-preview.8");

        Assert.Equal("9.0.1", Assert.IsType<PackageTarget.Available>(version).Version.Value);
    }

    [Fact]
    public void ResolveLatestTargetVersion_NoStableVersion_ReturnsLatestCommonPrerelease()
    {
        string[] apiVersions = ["9.0.0-preview.8", "9.0.0-preview.9", "9.0.0-preview.10"];
        string[] coreVersions = ["9.0.0-preview.8", "9.0.0-preview.9"];

        var version = V9PackageVersionResolver.Resolve(apiVersions, coreVersions, 9, "9.0.0-preview.8");

        Assert.Equal("9.0.0-preview.9", Assert.IsType<PackageTarget.Available>(version).Version.Value);
    }

    [Fact]
    public void ResolveLatestTargetVersion_SelectsACommonReleaseAtTheCompatibilityFloor()
    {
        string[] apiVersions = ["9.0.0-preview.7", "9.0.0-preview.8", "9.0.0-preview.9"];
        string[] coreVersions = ["9.0.0-preview.7", "9.0.0-preview.8"];

        var version = V9PackageVersionResolver.Resolve(apiVersions, coreVersions, 9, "9.0.0-preview.8");

        Assert.Equal("9.0.0-preview.8", Assert.IsType<PackageTarget.Available>(version).Version.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveLatestTargetVersion_RejectsOlderReleasesAndPartialPublication(bool apiPublished)
    {
        string[] apiVersions = apiPublished ? ["9.0.0-preview.7", "9.0.0-preview.8"] : ["9.0.0-preview.7"];
        string[] coreVersions = ["9.0.0-preview.7"];

        var result = V9PackageVersionResolver.Resolve(apiVersions, coreVersions, 9, "9.0.0-preview.8");

        Assert.IsType<PackageTarget.NoCompatibleVersion>(result);
    }

    [Fact]
    public void ResolveLatestTargetVersion_RequiresTheFiksClientVersionWhenTheAppReferencesIt()
    {
        string[] appVersions = ["9.0.0-preview.15", "9.0.0-preview.16"];

        var version = V9PackageVersionResolver.Resolve(
            appVersions,
            appVersions,
            9,
            "9.0.0-preview.10",
            fiksVersions: ["9.0.0-preview.15"]
        );

        Assert.Equal("9.0.0-preview.15", Assert.IsType<PackageTarget.Available>(version).Version.Value);
        var missing = V9PackageVersionResolver.Resolve(
            appVersions,
            appVersions,
            9,
            "9.0.0-preview.10",
            fiksVersions: []
        );
        Assert.True(Assert.IsType<PackageTarget.NoCompatibleVersion>(missing).IncludesFiksClient);
    }

    [Fact]
    public void LatestOfMajor_PrefersStableAndIgnoresOtherMajors()
    {
        Assert.Equal(
            "9.0.1",
            V9PackageVersionResolver.LatestOfMajor(["8.0.3", "9.0.1", "9.1.0-preview.1", "10.0.0"], 9)
        );
        Assert.Equal(
            "9.0.0-preview.2",
            V9PackageVersionResolver.LatestOfMajor(["8.0.3", "9.0.0-preview.1", "9.0.0-preview.2"], 9)
        );
        Assert.Equal("9.0.0.1", V9PackageVersionResolver.LatestOfMajor(["9.0.0", "9.0.0.1", "9.0.0-preview.9"], 9));
        Assert.Null(V9PackageVersionResolver.LatestOfMajor(["0.8.0", "8.0.3"], 9));
    }
}
