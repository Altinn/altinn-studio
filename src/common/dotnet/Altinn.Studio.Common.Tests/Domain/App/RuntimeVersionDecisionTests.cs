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
        var refusal = Refused<RuntimeVersionRefusal.SetByFormsApp>(Accept(WithRuntimeVersion, FormsApp(library)));

        Assert.Equal(_nine, refusal.Declared);
        Assert.Equal(library, refusal.Library.Version);
    }

    [Theory]
    [InlineData("10.0.0-preview.1")]
    [InlineData("10.0.0")]
    public void Accept_StopsForLibrariesNewerThanTheContract(string library)
    {
        Assert.Equal(
            library,
            Refused<RuntimeVersionRefusal.UnknownForLibrary>(Accept(spec: null, FormsApp(library))).Library.Version
        );
    }

    [Theory]
    [InlineData("9.*")]
    [InlineData("9.0.*")]
    [InlineData("9.0.0-*")]
    [InlineData("9.0.0-r*")]
    [InlineData("9.0.0-preview.1*")]
    public void Accept_StopsForAFloatingVersionThatCanResolveToOneThatImplementsTheContract(string library)
    {
        Assert.Equal(
            library,
            Refused<RuntimeVersionRefusal.LibraryVersionNotExact>(Accept(spec: null, FormsApp(library))).Library.Version
        );
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public void Accept_StopsForADeploymentFileBeforeRuntimeVersionsAndNamesTheFirstVersionThatHasOne(string library)
    {
        var refusal = Refused<RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions>(
            Accept(WithoutRuntimeVersion, FormsApp(library))
        );

        Assert.Equal(library, refusal.Library.Version);
        Assert.Equal("9.0.0-rc.1", refusal.FirstLibraryVersion.Value);
    }

    [Fact]
    public void Accept_StopsForADeploymentFileWhenTheLibrariesCannotBeRead()
    {
        var refusal = Refused<RuntimeVersionRefusal.LibraryVersionUnknown>(
            Accept(WithoutRuntimeVersion, ("App/App.csproj", Project("Altinn.App.Api", "$(AltinnVersion)")))
        );

        Assert.Equal("Altinn.App.Api", refusal.Reference?.Name);
    }

    [Fact]
    public void Accept_StopsForAV9AppWhoseIndexPageLoadsTheFrontendOfV8()
    {
        var refusal = Refused<RuntimeVersionRefusal.LibraryAndFrontendDisagree>(
            Accept(
                spec: null,
                ("App/App.csproj", Project("Altinn.App.Api", "9.0.0")),
                ("App/views/Home/Index.cshtml", Index("4.37.0"))
            )
        );

        Assert.Equal("9.0.0", refusal.Library.Version);
        Assert.Equal("4.37.0", refusal.Frontend.Value);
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
        Refused<RuntimeVersionRefusal.MissingInSpecFile>(Accept(WithoutRuntimeVersion, OtherApp()));
    }

    [Fact]
    public void Accept_StopsWhenAnAppOfAnotherKindSetsARuntimeVersionTheContractDoesNotKnow()
    {
        Assert.Equal(
            10,
            Refused<RuntimeVersionRefusal.UnknownInSpecFile>(
                Accept(WithoutRuntimeVersion + "spec:\n  runtimeVersion: 10\n", OtherApp())
            ).Declared.Number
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

    private static T Refused<T>(ReleaseDecision decision)
        where T : RuntimeVersionRefusal =>
        Assert.IsType<T>(Assert.IsType<ReleaseDecision.RefusedRuntimeVersion>(decision).Refusal);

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
