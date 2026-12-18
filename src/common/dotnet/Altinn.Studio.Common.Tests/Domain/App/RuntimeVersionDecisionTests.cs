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
    [InlineData("9.0.0-preview.19")]
    [InlineData("9.0.0-preview.20")]
    [InlineData("9.0.0-rc.0")]
    [InlineData("9.0.0-rc.1")]
    [InlineData("9.0.0-rc.2")]
    [InlineData("9.0.0")]
    [InlineData("9.4.2")]
    [InlineData("9.0.0-RC.1")]
    [InlineData("[9.0.0]")]
    [InlineData("[9.0.0-rc.1,9.0.0-RC.1]")]
    [InlineData("[9.0,9.0.0]")]
    public void Accept_GivesAFormsAppTheRuntimeVersionItsLibraryImplies(string library)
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
    [InlineData("8.12.0-*")]
    [InlineData("9.0.0-preview.18")]
    [InlineData("9.0.0-preview.9")]
    [InlineData("[8.0.0,9.0.0-0)")]
    public void Accept_GivesNoRuntimeVersionToLibrariesFromBeforeTheFirstRuntimeVersion(string library)
    {
        AssertWithoutRuntimeVersion(Accept(spec: null, FormsApp(library)));
    }

    // A build of a pull request carries the libraries being made for the runtime version, whichever prerelease it builds
    // on, so its experimental packages count from the first prerelease of the range's first release.
    [Theory]
    [InlineData("9.0.0-preview.17.pr.22471.g4918d52e")]
    [InlineData("9.0.0-preview.18.dev.97")]
    [InlineData("9.0.0-preview.4.pr.1.gabcdef12")]
    [InlineData("9.0.0-pr.1973.branch.bffb1113")]
    [InlineData("9.0.0-0")]
    [InlineData("9.0.1-pr.22471.g4918d52e")]
    [InlineData("9.4.3-pr.22471.g4918d52e")]
    public void Accept_GivesAnExperimentalPackageOfTheLibrariesItsRuntimeVersion(string library)
    {
        Assert.Equal(_nine, OnRuntimeVersion(Accept(spec: null, ExperimentalFormsApp(library))).RuntimeVersion);
    }

    // The published packages still start at the range's first version.
    [Theory]
    [InlineData("9.0.0-preview.17.pr.22471.g4918d52e")]
    [InlineData("9.0.0-0")]
    public void Accept_GivesThePublishedPackagesNoRuntimeVersionBeforeTheFirstVersion(string library)
    {
        AssertWithoutRuntimeVersion(Accept(spec: null, FormsApp(library)));
    }

    [Theory]
    [InlineData("8.12.17-pr.6918.publish-smoke.b6083bfe")]
    [InlineData("8.99.0-pr.1.gabcdef12")]
    public void Accept_GivesNoRuntimeVersionToAnExperimentalPackageOfEarlierLibraries(string library)
    {
        AssertWithoutRuntimeVersion(Accept(spec: null, ExperimentalFormsApp(library)));
    }

    [Fact]
    public void Accept_RefusesAnExperimentalPackageAfterTheLastRuntimeVersion()
    {
        Refused<RuntimeVersionRefusal.UnknownForLibrary>(
            Accept(spec: null, ExperimentalFormsApp("10.0.0-preview.1.pr.1.gabcdef12"))
        );
    }

    // NuGet reads all of these, so a v8 app that wrote its version so was accepted before, and still is.
    [Theory]
    [InlineData("8.11", "8.11.0")]
    [InlineData("8", "8.0.0")]
    [InlineData("8.11.1.0", "8.11.1")]
    [InlineData("[8.11.1.0]", "8.11.1")]
    [InlineData("08.11.1", "8.11.1")]
    [InlineData(" [ 8.11.1 ] ", "8.11.1")]
    [InlineData("00000000008.11.1", "8.11.1")]
    public void Accept_GivesAV8LibraryWrittenAnyWayNuGetReadsItsVersion(string library, string recorded)
    {
        var release = Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(
            Assert.IsType<ReleaseDecision.Accepted>(Accept(spec: null, FormsApp(library))).Release
        );

        Assert.Equal(recorded, release.LibraryVersion?.Value);
    }

    // These can give a version on either side of the first one. Without the file the app is released without a runtime
    // version, with no library version recorded, and gets the setup v8 apps have.
    [Theory]
    [InlineData("9.0.0-preview.*")]
    [InlineData("9.0.0-pre*")]
    [InlineData("9.0.0-*")]
    [InlineData("9.0.0-preview.1*")]
    [InlineData("[8.0.0,9.0.0)")]
    [InlineData("[8.0.0,10.0.0)")]
    [InlineData("[8.0.0,)")]
    [InlineData("8.2147483647.*")]
    public void Accept_GivesNoRuntimeVersionWhenTheVersionCanBeOnEitherSideOfTheFirst(string library)
    {
        var release = Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(
            Assert.IsType<ReleaseDecision.Accepted>(Accept(spec: null, FormsApp(library))).Release
        );
        Assert.Null(release.LibraryVersion);

        Assert.Equal(
            library,
            Refused<RuntimeVersionRefusal.LibraryVersionNotExact>(
                Accept(WithoutRuntimeVersion, FormsApp(library))
            ).Library.Version
        );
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
    public void Accept_GivesNoRuntimeVersionToAnAppThatIsNotAFormsAppWithoutASpecFile()
    {
        AssertWithoutRuntimeVersion(Accept(spec: null, OtherApp()));
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("8.11.0")]
    public void Accept_RefusesAFormsAppThatSetsARuntimeVersion(string library)
    {
        var refusal = Refused<RuntimeVersionRefusal.SetByFormsApp>(Accept(WithRuntimeVersion, FormsApp(library)));

        Assert.Equal(_nine, refusal.Declared);
        Assert.Equal(library, refusal.Library.Version);
    }

    // The page loads the script, whatever its meta tag says.
    [Fact]
    public void Accept_RefusesAV9LibraryWithAPageThatLoadsTheFrontendOfV8DespiteItsMetaTag()
    {
        var refusal = Refused<RuntimeVersionRefusal.LibraryAndFrontendDisagree>(
            Accept(
                spec: null,
                FormsApp("9.0.0"),
                (
                    "App/views/Home/Index.cshtml",
                    "<html><head><meta data-altinn-app-frontend-version=\"5\" /></head><body>"
                        + "<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js\"></script>"
                        + "</body></html>"
                )
            )
        );

        Assert.Equal("4", refusal.Frontend.Value);
    }

    [Theory]
    [InlineData("10.0.0-preview.1")]
    [InlineData("10.0.0")]
    public void Accept_RefusesLibrariesNewerThanTheContract(string library)
    {
        Assert.Equal(
            library,
            Refused<RuntimeVersionRefusal.UnknownForLibrary>(Accept(spec: null, FormsApp(library))).Library.Version
        );
    }

    [Theory]
    [InlineData("9.*")]
    [InlineData("9.0.*")]
    [InlineData("9.0.0-rc.1*")]
    [InlineData("[9.0.0,10.0.0)")]
    [InlineData("[9.0.0,)")]
    public void Accept_RefusesAVersionThatIsNotExactButAtOrAfterTheFirst(string library)
    {
        Assert.Equal(
            library,
            Refused<RuntimeVersionRefusal.LibraryVersionNotExact>(Accept(spec: null, FormsApp(library))).Library.Version
        );
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    [InlineData("9.0.0-preview.18")]
    public void Accept_RefusesASpecFileBeforeRuntimeVersionsAndNamesTheFirstVersionThatHasOne(string library)
    {
        var refusal = Refused<RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions>(
            Accept(WithoutRuntimeVersion, FormsApp(library))
        );

        Assert.Equal(library, refusal.Library.Version);
        Assert.Equal("9.0.0-preview.19", refusal.FirstLibraryVersion.Value);
    }

    [Fact]
    public void Accept_RefusesASpecFileWhenTheLibraryCannotBeRead()
    {
        var refusal = Refused<RuntimeVersionRefusal.LibraryVersionUnknown>(
            Accept(WithoutRuntimeVersion, ("App/App.csproj", Project("Altinn.App.Api", "$(AltinnVersion)")))
        );

        Assert.Equal("Altinn.App.Api", refusal.Reference?.Name);
    }

    [Fact]
    public void Accept_RefusesAV9AppWhoseIndexPageLoadsTheFrontendOfV8()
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
    public void Accept_TakesTheRuntimeVersionACustomAppSets()
    {
        Assert.Equal(_nine, OnRuntimeVersion(Accept(WithRuntimeVersion, OtherApp())).RuntimeVersion);
    }

    [Fact]
    public void Accept_RefusesACustomAppThatSetsNoRuntimeVersion()
    {
        Refused<RuntimeVersionRefusal.MissingInSpecFile>(Accept(WithoutRuntimeVersion, OtherApp()));
    }

    [Fact]
    public void Accept_RefusesACustomAppThatSetsARuntimeVersionTheContractDoesNotKnow()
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
    public void RuntimeVersion_ParsesTheNumberInTheNameOfAContractFile(string name, int number)
    {
        Assert.True(RuntimeVersion.TryParse(name, out RuntimeVersion version));
        Assert.Equal(number, version.Number);
        Assert.Equal(name, version.ToString());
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
    public void RuntimeVersion_RefusesAnythingElse(string? name)
    {
        Assert.False(RuntimeVersion.TryParse(name, out RuntimeVersion version));
        Assert.Throws<InvalidOperationException>(() => version.Number);
    }

    [Fact]
    public void RuntimeVersionSupport_RefusesAnEmptyRange()
    {
        Assert.Throws<ArgumentException>(() =>
            RuntimeVersionSupport.Create(_nine, Semantic("10.0.0"), Semantic("10.0.0"))
        );
    }

    [Fact]
    public void DecideRuntimeVersion_GivesAFormsAppWithAnInvalidSpecFileTheRuntimeVersionOfItsLibrary()
    {
        AppDescription app = TestAppSource.Describe(FormsApp("9.0.0"), (AppSpec.FilePath, "spec: [unclosed"));

        var decision = Assert.IsType<RuntimeVersionDecision.OnRuntimeVersion>(
            app.DecideRuntimeVersion(TestContract.Value)
        );

        Assert.Equal(_nine, decision.Version);
        Assert.Equal(AppSpec.Default, decision.Spec);
        Assert.IsType<ReleaseDecision.RefusedSpec>(app.AcceptRelease(TestContract.Value, TestContract.Owner));
    }

    [Fact]
    public void DecideRuntimeVersion_RefusesAnAppWhoseRuntimeVersionIsInAnInvalidSpecFile()
    {
        AppDescription app = TestAppSource.Describe(OtherApp(), (AppSpec.FilePath, "spec: [unclosed"));

        var decision = Assert.IsType<RuntimeVersionDecision.Refused>(app.DecideRuntimeVersion(TestContract.Value));

        Assert.IsType<RuntimeVersionRefusal.SpecFileNotValid>(decision.Refusal);
        Assert.IsType<ReleaseDecision.RefusedSpec>(app.AcceptRelease(TestContract.Value, TestContract.Owner));
    }

    [Fact]
    public void DecideRuntimeVersion_DecidesForAnAppAReleaseOfWhichIsRefusedForAnExportAttribute()
    {
        AppDescription app = TestAppSource.Describe(
            FormsApp("9.0.0"),
            (".gitattributes", "App/App.csproj export-ignore")
        );

        Assert.IsType<RuntimeVersionDecision.OnRuntimeVersion>(app.DecideRuntimeVersion(TestContract.Value));
        Assert.IsType<ReleaseDecision.RefusedExportAttributes>(
            app.AcceptRelease(TestContract.Value, TestContract.Owner)
        );
    }

    // A developer declares the runtime version of the app's library for a local run, where the files cannot tell it.

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.4.2")]
    [InlineData("[9.0.0]")]
    public void Declared_GivesTheVersionTheLibraryAlsoImplies(string library)
    {
        Assert.Equal(_nine, OnRuntimeVersion(Declare(_nine, FormsApp(library))).Version);
    }

    [Fact]
    public void Declared_GivesTheVersionAnExperimentalPackageAlsoImplies()
    {
        Assert.Equal(_nine, OnRuntimeVersion(Declare(_nine, ExperimentalFormsApp("9.0.0-preview.18.dev.97"))).Version);
    }

    // The libraries built from source, as the integration tests reference them from a local feed, or a range.
    [Theory]
    [InlineData("*-*")]
    [InlineData("*")]
    [InlineData("9.*")]
    [InlineData("9.0.0-rc.*")]
    [InlineData("[8.0.0,10.0.0)")]
    public void Declared_GivesTheDeclaredVersionWhenTheRangeCannotTell(string library)
    {
        RuntimeVersionDecision.OnRuntimeVersion on = OnRuntimeVersion(Declare(_nine, FormsApp(library)));

        Assert.Equal(_nine, on.Version);
        Assert.Equal(AppSpec.Default, on.Spec);
    }

    [Fact]
    public void Declared_GivesTheDeclaredVersionAndTheSpecFileWhenTheRangeCannotTell()
    {
        RuntimeVersionDecision.OnRuntimeVersion on = OnRuntimeVersion(
            Declare(_nine, FormsApp("*-*"), (AppSpec.FilePath, WithoutRuntimeVersion))
        );

        Assert.Equal(_nine, on.Version);
    }

    // The app references the library's projects, which the files do not show, with deployment/app.yaml or without.
    [Fact]
    public void Declared_GivesTheDeclaredVersionToAnAppWithoutAPackageOfTheLibrary()
    {
        Assert.Equal(_nine, OnRuntimeVersion(Declare(_nine, OtherApp())).Version);
        Assert.Equal(
            _nine,
            OnRuntimeVersion(Declare(_nine, OtherApp(), (AppSpec.FilePath, WithoutRuntimeVersion))).Version
        );
    }

    [Fact]
    public void Declared_GivesTheDeclaredVersionWhenTheLibraryCannotBeRead()
    {
        (string, string) app = ("App/App.csproj", Project("Altinn.App.Api", "$(AltinnVersion)"));

        Assert.Equal(_nine, OnRuntimeVersion(Declare(_nine, app)).Version);
        Assert.Equal(_nine, OnRuntimeVersion(Declare(_nine, app, (AppSpec.FilePath, WithoutRuntimeVersion))).Version);
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("8.*")]
    [InlineData("9.0.0-preview.17")]
    public void Declared_RefusesALibraryOfNoRuntimeVersionAndNamesBoth(string library)
    {
        var refusal = Refused<RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary>(Declare(_nine, FormsApp(library)));

        Assert.Equal(_nine, refusal.Declared);
        Assert.Equal(library, refusal.Library.Version);
        Assert.Null(refusal.Implied);
    }

    [Fact]
    public void Declared_RefusesARangeThatHoldsNoVersionOfTheDeclaredOne()
    {
        var refusal = Refused<RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary>(
            Declare(_nine, FormsApp("[10.0.0,)"))
        );

        Assert.Equal("[10.0.0,)", refusal.Library.Version);
        Assert.Null(refusal.Implied);
    }

    [Fact]
    public void Declared_RefusesALibraryOfAnotherRuntimeVersionAndNamesBoth()
    {
        AppContract contract = ContractWithTen();

        var refusal = Refused<RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary>(
            Declare(_nine, contract, FormsApp("10.0.0"))
        );

        Assert.Equal(_nine, refusal.Declared);
        Assert.Equal(Version(10), refusal.Implied);
        Assert.Equal(Version(10), OnRuntimeVersion(Declare(Version(10), contract, FormsApp("10.0.0"))).Version);
    }

    [Fact]
    public void Declared_RefusesAVersionTheContractDoesNotKnow()
    {
        Assert.Equal(
            Version(10),
            Refused<RuntimeVersionRefusal.OfDeclaredVersion.Unknown>(Declare(Version(10), FormsApp("*-*"))).Declared
        );
    }

    // What refuses a forms app without a declared version refuses it with one.

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("*-*")]
    public void Declared_RefusesAFormsAppThatSetsARuntimeVersion(string library)
    {
        var refusal = Refused<RuntimeVersionRefusal.SetByFormsApp>(
            Declare(_nine, FormsApp(library), (AppSpec.FilePath, WithRuntimeVersion))
        );

        Assert.Equal(library, refusal.Library.Version);
    }

    [Fact]
    public void Declared_RefusesASpecFileThatSetsARuntimeVersionForAnAppWithoutAPackage()
    {
        var refusal = Refused<RuntimeVersionRefusal.OfDeclaredVersion.SetInSpecFile>(
            Declare(_nine, OtherApp(), (AppSpec.FilePath, WithRuntimeVersion))
        );

        Assert.Equal(_nine, refusal.Declared);
        Assert.Equal(_nine, refusal.InSpecFile);
    }

    [Fact]
    public void Declared_RefusesASpecFileBeforeRuntimeVersions()
    {
        Refused<RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions>(
            Declare(_nine, FormsApp("8.11.0"), (AppSpec.FilePath, WithoutRuntimeVersion))
        );
    }

    [Fact]
    public void Declared_RefusesLibrariesNewerThanTheContract()
    {
        Refused<RuntimeVersionRefusal.UnknownForLibrary>(Declare(_nine, FormsApp("10.0.0")));
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("*-*")]
    public void Declared_RefusesALibraryWithTheFrontendOfV8(string library)
    {
        var refusal = Refused<RuntimeVersionRefusal.LibraryAndFrontendDisagree>(
            Declare(_nine, FormsApp(library), ("App/views/Home/Index.cshtml", Index("4.37.0")))
        );

        Assert.Equal("4.37.0", refusal.Frontend.Value);
    }

    [Fact]
    public void Declared_RefusesAnAppWithoutAPackageWithTheFrontendOfV8()
    {
        var refusal = Refused<RuntimeVersionRefusal.OfDeclaredVersion.FrontendOfV8>(
            Declare(_nine, OtherApp(), ("App/views/Home/Index.cshtml", Index("4.37.0")))
        );

        Assert.Equal(_nine, refusal.Declared);
        Assert.Equal("4.37.0", refusal.Frontend.Value);
    }

    // A release is decided from the files alone.
    [Fact]
    public void Declared_LeavesTheReleaseDecisionAsTheFilesGiveIt()
    {
        AppDescription app = TestAppSource.Describe(
            FormsApp("*-*"),
            OtherApp(),
            (AppSpec.FilePath, WithoutRuntimeVersion)
        );

        Assert.IsType<RuntimeVersionDecision.OnRuntimeVersion>(app.DecideRuntimeVersion(TestContract.Value, _nine));
        Assert.IsType<RuntimeVersionRefusal.LibraryVersionNotExact>(
            Assert.IsType<RuntimeVersionDecision.Refused>(app.DecideRuntimeVersion(TestContract.Value)).Refusal
        );
        Refused<RuntimeVersionRefusal.LibraryVersionNotExact>(
            app.AcceptRelease(TestContract.Value, TestContract.Owner)
        );
    }

    // The test contract, with runtime version 10 for the libraries of v10.
    private static AppContract ContractWithTen()
    {
        AppContract contract = TestContract.Value;
        return new AppContract(
            contract.ImageLabels,
            [
                .. contract.FormsAppRuntimeVersions,
                RuntimeVersionSupport.Create(Version(10), Semantic("10.0.0-rc.1"), Semantic("11.0.0-0")),
            ],
            contract.RuntimeVersions
        );
    }

    private static RuntimeVersionDecision Declare(
        RuntimeVersion declared,
        params (string Path, string Content)[] files
    ) => Declare(declared, TestContract.Value, files);

    private static RuntimeVersionDecision Declare(
        RuntimeVersion declared,
        AppContract contract,
        params (string Path, string Content)[] files
    ) => TestAppSource.Describe(files).DecideRuntimeVersion(contract, declared);

    private static T Refused<T>(RuntimeVersionDecision decision)
        where T : RuntimeVersionRefusal =>
        Assert.IsType<T>(Assert.IsType<RuntimeVersionDecision.Refused>(decision).Refusal);

    private static RuntimeVersionDecision.OnRuntimeVersion OnRuntimeVersion(RuntimeVersionDecision decision) =>
        Assert.IsType<RuntimeVersionDecision.OnRuntimeVersion>(decision);

    private static T Refused<T>(ReleaseDecision decision)
        where T : RuntimeVersionRefusal =>
        Assert.IsType<T>(Assert.IsType<ReleaseDecision.RefusedRuntimeVersion>(decision).Refusal);

    private static void AssertWithoutRuntimeVersion(ReleaseDecision decision) =>
        Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(Assert.IsType<ReleaseDecision.Accepted>(decision).Release);

    private static AcceptedRelease.OnRuntimeVersion OnRuntimeVersion(ReleaseDecision decision) =>
        Assert.IsType<AcceptedRelease.OnRuntimeVersion>(Assert.IsType<ReleaseDecision.Accepted>(decision).Release);

    // Accepts a release of an app with these files and a Dockerfile, and with this deployment/app.yaml unless it is
    // null.
    private static ReleaseDecision Accept(string? spec, params (string Path, string Content)[] files) =>
        TestAppSource
            .Describe([.. files, OtherApp(), .. spec is null ? [] : new[] { (AppSpec.FilePath, spec) }])
            .AcceptRelease(TestContract.Value, TestContract.Owner);

    private static RuntimeVersion Version(int number) =>
        RuntimeVersion.TryCreate(number, out RuntimeVersion version) ? version : throw new ArgumentException(null);

    private static SemanticVersion Semantic(string value) =>
        SemanticVersion.TryParse(value, out SemanticVersion? version) ? version : throw new ArgumentException(value);

    private static (string Path, string Content) OtherApp() => ("Dockerfile", "FROM scratch");

    private static (string Path, string Content) FormsApp(string library) =>
        ("App/App.csproj", Project("Altinn.App.Api", library));

    private static (string Path, string Content) ExperimentalFormsApp(string library) =>
        ("App/App.csproj", Project("Altinn.App.Api.Experimental", library));

    private static string Project(string package, string version) =>
        $"<Project><ItemGroup><PackageReference Include=\"{package}\" Version=\"{version}\" /></ItemGroup></Project>";

    private static string Index(string version) =>
        $"<html><body><script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/{version}/altinn-app-frontend.js\"></script></body></html>";
}
