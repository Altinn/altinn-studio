using System;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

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
    public void Decide_GivesAFormAppTheRuntimeVersionItsLibrariesImply(string library)
    {
        Assert.Equal(
            new RuntimeVersionDecision.Decided(_nine, DecidedBy.FormsAppLibraryVersion),
            Decide(FormsApp(library), spec: null)
        );
        Assert.Equal(
            new RuntimeVersionDecision.Decided(_nine, DecidedBy.FormsAppLibraryVersion),
            Decide(FormsApp(library), WithoutRuntimeVersion)
        );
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
    public void Decide_GivesLegacyToLibrariesFromBeforeTheFirstRuntimeVersion(string library)
    {
        Assert.IsType<RuntimeVersionDecision.Legacy>(Decide(FormsApp(library), spec: null));
    }

    [Fact]
    public void Decide_GivesLegacyToAV8AppThatGetsTheLibrariesThroughAPackageOfItsOwn()
    {
        AppDescription app = Describe(
            ("App/App.csproj", Project("Dibk.Altinn.App", "2.0.0")),
            ("App/views/Home/Index.cshtml", Index("4.37.0"))
        );

        Assert.IsType<RuntimeVersionDecision.Legacy>(Decide(app, spec: null));
    }

    [Fact]
    public void Decide_GivesLegacyToAnAppOfAnotherKindWithoutADeploymentFile()
    {
        Assert.IsType<RuntimeVersionDecision.Legacy>(Decide(OtherApp(), spec: null));
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("8.11.0")]
    public void Decide_StopsWhenAFormAppSetsARuntimeVersion(string library)
    {
        AssertStopped(RuntimeVersionStopReason.RuntimeVersionInFormsApp, Decide(FormsApp(library), WithRuntimeVersion));
    }

    [Theory]
    [InlineData("10.0.0-preview.1")]
    [InlineData("10.0.0")]
    public void Decide_StopsForLibrariesNewerThanTheContract(string library)
    {
        AssertStopped(RuntimeVersionStopReason.UnknownRuntimeVersion, Decide(FormsApp(library), spec: null));
    }

    [Theory]
    [InlineData("9.*")]
    [InlineData("9.0.*")]
    [InlineData("9.0.0-*")]
    [InlineData("9.0.0-r*")]
    [InlineData("9.0.0-preview.1*")]
    public void Decide_StopsForAFloatingVersionThatCanResolveToOneThatImplementsTheContract(string library)
    {
        AssertStopped(RuntimeVersionStopReason.FormsAppLibraryVersionNotExact, Decide(FormsApp(library), spec: null));
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public void Decide_StopsForADeploymentFileInALegacyAppAndNamesTheFirstVersionToUpgradeTo(string library)
    {
        RuntimeVersionDecision decision = Decide(FormsApp(library), WithoutRuntimeVersion);

        AssertStopped(RuntimeVersionStopReason.DeploymentFileInLegacyApp, decision);
        Assert.Contains(
            "Upgrade to Altinn.App.Api 9.0.0-rc.1 or later",
            ((RuntimeVersionDecision.Stopped)decision).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Decide_StopsForADeploymentFileWhenTheLibrariesCannotBeRead()
    {
        AppDescription app = Describe(("App/App.csproj", Project("Altinn.App.Api", "$(AltinnVersion)")));

        AssertStopped(RuntimeVersionStopReason.FormsAppLibraryVersionNotExact, Decide(app, WithoutRuntimeVersion));
    }

    [Fact]
    public void Decide_StopsForAV9AppWhoseIndexPageLoadsTheFrontendOfV8()
    {
        AppDescription app = Describe(
            ("App/App.csproj", Project("Altinn.App.Api", "9.0.0")),
            ("App/views/Home/Index.cshtml", Index("4.37.0"))
        );

        AssertStopped(RuntimeVersionStopReason.InconsistentApp, Decide(app, spec: null));
    }

    [Fact]
    public void Decide_GivesLegacyToAPreviewWhoseIndexPageLoadsTheFrontendOfV8()
    {
        AppDescription app = Describe(
            ("App/App.csproj", Project("Altinn.App.Api", "9.0.0-preview.17")),
            ("App/views/Home/Index.cshtml", Index("4.37.0"))
        );

        Assert.IsType<RuntimeVersionDecision.Legacy>(Decide(app, spec: null));
    }

    [Fact]
    public void Decide_TakesTheRuntimeVersionAnAppOfAnotherKindSets()
    {
        Assert.Equal(
            new RuntimeVersionDecision.Decided(_nine, DecidedBy.DeploymentFile),
            Decide(OtherApp(), WithRuntimeVersion)
        );
    }

    [Fact]
    public void Decide_StopsWhenAnAppOfAnotherKindSetsNoRuntimeVersion()
    {
        AssertStopped(RuntimeVersionStopReason.RuntimeVersionMissing, Decide(OtherApp(), WithoutRuntimeVersion));
    }

    [Fact]
    public void Decide_StopsWhenAnAppOfAnotherKindSetsARuntimeVersionTheContractDoesNotKnow()
    {
        AssertStopped(
            RuntimeVersionStopReason.UnknownRuntimeVersion,
            Decide(OtherApp(), WithoutRuntimeVersion + "spec:\n  runtimeVersion: 10\n")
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

    private static void AssertStopped(RuntimeVersionStopReason reason, RuntimeVersionDecision decision) =>
        Assert.Equal(reason, Assert.IsType<RuntimeVersionDecision.Stopped>(decision).Reason);

    private static RuntimeVersionDecision Decide(AppDescription app, string? spec) =>
        RuntimeVersionDecision.Decide(app, spec is null ? null : Spec(spec), TestContract.Value);

    private static AppSpec Spec(string yaml)
    {
        var reader = new AppSpecReader();
        reader.Read(TestAppSource.Path(AppSpec.FilePath), yaml);
        return Assert.IsType<AppSpecReading.Read>(reader.Build()).Spec;
    }

    private static RuntimeVersion Version(int number) =>
        RuntimeVersion.TryCreate(number, out RuntimeVersion version) ? version : throw new ArgumentException(null);

    private static SemanticVersion Semantic(string value) =>
        SemanticVersion.TryParse(value, out SemanticVersion? version) ? version : throw new ArgumentException(value);

    private static AppDescription OtherApp() => Describe(("Dockerfile", "FROM scratch"));

    private static AppDescription FormsApp(string library) =>
        Describe(("App/App.csproj", Project("Altinn.App.Api", library)));

    private static AppDescription Describe(params (string Path, string Content)[] files)
    {
        var reader = new AppDescriptionReader();
        foreach ((string path, string content) in files)
        {
            AppFilePath parsed = TestAppSource.Path(path);
            if (reader.Accepts(parsed))
            {
                reader.Read(parsed, new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(content)));
            }
        }

        return reader.Build();
    }

    private static string Project(string package, string version) =>
        $"<Project><ItemGroup><PackageReference Include=\"{package}\" Version=\"{version}\" /></ItemGroup></Project>";

    private static string Index(string version) =>
        $"<html><body><script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/{version}/altinn-app-frontend.js\"></script></body></html>";
}
