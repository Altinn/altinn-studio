using System;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// The runtime version that accepting a release decides, from the app's files.
public sealed class RuntimeVersionDecisionTests
{
    private const string WithoutRuntimeVersion = "apiVersion: altinn.studio/v1\nkind: App\n";
    private const string WithRuntimeVersion = WithoutRuntimeVersion + "spec:\n  runtimeVersion: 9\n";

    private static readonly RuntimeVersion _nine = Version(9);

    [Theory]
    [InlineData("9.0.0-rc.1")]
    [InlineData("9.0.0-rc.2")]
    [InlineData("9.0.0")]
    [InlineData("9.4.2")]
    public void Accept_GivesAFormAppTheRuntimeVersionItsLibrariesImply(string library)
    {
        Assert.Equal(_nine, OnRuntimeVersion(Accept(spec: null, FormsApp(library))).RuntimeVersion);
        Assert.Equal(_nine, OnRuntimeVersion(Accept(WithoutRuntimeVersion, FormsApp(library))).RuntimeVersion);
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("7.15.2")]
    [InlineData("8.*")]
    [InlineData("9.0.0-preview.4")]
    [InlineData("9.0.0-preview.17")]
    [InlineData("9.0.0-pr.1973.branch.bffb1113")]
    [InlineData("9.0.0-preview.*")]
    [InlineData("9.0.0-pre*")]
    public void Accept_GivesNoRuntimeVersionToLibrariesFromBeforeTheFirstRuntimeVersion(string library)
    {
        AssertWithoutRuntimeVersion(Accept(spec: null, FormsApp(library)));
    }

    [Fact]
    public void Accept_GivesNoRuntimeVersionToAV8AppThatGetsTheLibrariesThroughAPackageOfItsOwn()
    {
        AssertWithoutRuntimeVersion(
            Accept(
                spec: null,
                ("App/App.csproj", Project("Dibk.Altinn.App", "2.0.0")),
                ("App/views/Home/Index.cshtml", Index("4.37.0"))
            )
        );
    }

    [Fact]
    public void Accept_GivesNoRuntimeVersionToAnAppOfAnotherKindWithoutADeploymentFile()
    {
        AssertWithoutRuntimeVersion(Accept(spec: null, OtherApp()));
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("8.11.0")]
    public void Accept_StopsWhenAFormAppSetsARuntimeVersion(string library)
    {
        AssertStopped(RuntimeVersionStopReason.RuntimeVersionInFormsApp, Accept(WithRuntimeVersion, FormsApp(library)));
    }

    [Theory]
    [InlineData("10.0.0-preview.1")]
    [InlineData("10.0.0")]
    public void Accept_StopsForLibrariesNewerThanTheContract(string library)
    {
        AssertStopped(RuntimeVersionStopReason.UnknownRuntimeVersion, Accept(spec: null, FormsApp(library)));
    }

    [Theory]
    [InlineData("9.*")]
    [InlineData("9.0.*")]
    [InlineData("9.0.0-*")]
    [InlineData("9.0.0-r*")]
    [InlineData("9.0.0-preview.1*")]
    public void Accept_StopsForAFloatingVersionThatCanResolveToOneThatImplementsTheContract(string library)
    {
        AssertStopped(RuntimeVersionStopReason.FormsAppLibraryVersionNotExact, Accept(spec: null, FormsApp(library)));
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public void Accept_StopsForADeploymentFileWithoutRuntimeVersionAndNamesTheFirstVersionToUpgradeTo(string library)
    {
        ReleaseDecision decision = Accept(WithoutRuntimeVersion, FormsApp(library));

        AssertStopped(RuntimeVersionStopReason.DeploymentFileWithoutRuntimeVersion, decision);
        Assert.Contains(
            "Upgrade to Altinn.App.Api 9.0.0-rc.1 or later",
            ((ReleaseDecision.RefusedRuntimeVersion)decision).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Accept_StopsForADeploymentFileWhenTheLibrariesCannotBeRead()
    {
        AssertStopped(
            RuntimeVersionStopReason.FormsAppLibraryVersionNotExact,
            Accept(WithoutRuntimeVersion, ("App/App.csproj", Project("Altinn.App.Api", "$(AltinnVersion)")))
        );
    }

    [Fact]
    public void Accept_StopsForAV9AppWhoseIndexPageLoadsTheFrontendOfV8()
    {
        AssertStopped(
            RuntimeVersionStopReason.InconsistentApp,
            Accept(
                spec: null,
                ("App/App.csproj", Project("Altinn.App.Api", "9.0.0")),
                ("App/views/Home/Index.cshtml", Index("4.37.0"))
            )
        );
    }

    [Fact]
    public void Accept_GivesNoRuntimeVersionToAPreviewWhoseIndexPageLoadsTheFrontendOfV8()
    {
        AssertWithoutRuntimeVersion(
            Accept(
                spec: null,
                ("App/App.csproj", Project("Altinn.App.Api", "9.0.0-preview.17")),
                ("App/views/Home/Index.cshtml", Index("4.37.0"))
            )
        );
    }

    [Fact]
    public void Accept_TakesTheRuntimeVersionAnAppOfAnotherKindSets()
    {
        Assert.Equal(_nine, OnRuntimeVersion(Accept(WithRuntimeVersion, OtherApp())).RuntimeVersion);
    }

    [Fact]
    public void Accept_StopsWhenAnAppOfAnotherKindSetsNoRuntimeVersion()
    {
        AssertStopped(RuntimeVersionStopReason.RuntimeVersionMissing, Accept(WithoutRuntimeVersion, OtherApp()));
    }

    [Fact]
    public void Accept_StopsWhenAnAppOfAnotherKindSetsARuntimeVersionTheContractDoesNotKnow()
    {
        AssertStopped(
            RuntimeVersionStopReason.UnknownRuntimeVersion,
            Accept(WithoutRuntimeVersion + "spec:\n  runtimeVersion: 10\n", OtherApp())
        );
    }

    [Theory]
    [InlineData("9", 9)]
    [InlineData("10", 10)]
    [InlineData("9999", 9999)]
    public void RuntimeVersion_ParsesALabel(string label, int number)
    {
        Assert.True(RuntimeVersion.TryParse(label, out RuntimeVersion version));
        Assert.Equal(number, version.Number);
        Assert.Equal(label, version.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("8")]
    [InlineData("09")]
    [InlineData("+9")]
    [InlineData(" 9")]
    [InlineData("9.0")]
    [InlineData("10000")]
    public void RuntimeVersion_RefusesAnythingElse(string? label)
    {
        Assert.False(RuntimeVersion.TryParse(label, out RuntimeVersion version));
        Assert.Throws<InvalidOperationException>(() => version.Number);
    }

    [Fact]
    public void RuntimeVersionSupport_RefusesAnEmptyRange()
    {
        Assert.Throws<ArgumentException>(() =>
            RuntimeVersionSupport.Create(_nine, Semantic("10.0.0"), Semantic("10.0.0"))
        );
    }

    private static void AssertStopped(RuntimeVersionStopReason reason, ReleaseDecision decision) =>
        Assert.Equal(reason, Assert.IsType<ReleaseDecision.RefusedRuntimeVersion>(decision).Reason);

    private static void AssertWithoutRuntimeVersion(ReleaseDecision decision) =>
        Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(Assert.IsType<ReleaseDecision.Accepted>(decision).Release);

    private static AcceptedRelease.OnRuntimeVersion OnRuntimeVersion(ReleaseDecision decision) =>
        Assert.IsType<AcceptedRelease.OnRuntimeVersion>(Assert.IsType<ReleaseDecision.Accepted>(decision).Release);

    // Accepts a release of an app with these files, and with this deployment/app.yaml unless it is null.
    private static ReleaseDecision Accept(string? spec, params (string Path, string Content)[] files) =>
        TestAppSource
            .Describe(spec is null ? files : [.. files, (AppSpec.FilePath, spec)])
            .AcceptRelease(TestContract.Value);

    private static RuntimeVersion Version(int number) =>
        RuntimeVersion.TryCreate(number, out RuntimeVersion version) ? version : throw new ArgumentException(null);

    private static SemanticVersion Semantic(string value) =>
        SemanticVersion.TryParse(value, out SemanticVersion? version) ? version : throw new ArgumentException(value);

    private static (string Path, string Content) OtherApp() => ("Dockerfile", "FROM scratch");

    private static (string Path, string Content) FormsApp(string library) =>
        ("App/App.csproj", Project("Altinn.App.Api", library));

    private static string Project(string package, string version) =>
        $"<Project><ItemGroup><PackageReference Include=\"{package}\" Version=\"{version}\" /></ItemGroup></Project>";

    private static string Index(string version) =>
        $"<html><body><script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/{version}/altinn-app-frontend.js\"></script></body></html>";
}
