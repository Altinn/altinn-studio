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
    private static readonly RuntimeVersion _nine = Version(9);
    private static readonly RuntimeVersion _ten = Version(10);

    private static readonly RuntimeVersionSupport[] _contract = [Support(9, "9.0.0-preview.18", "10.0.0")];

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.0.0-preview.18")]
    [InlineData("9.4.2")]
    public void Decide_GivesTheRuntimeVersionTheLibrariesImplement(string altinnApp)
    {
        RuntimeVersionDecision decision = Decide(FormApp(altinnApp), hasDeploymentFile: false, declared: null);

        Assert.Equal(new RuntimeVersionDecision.Decided(_nine, DecidedBy.AltinnAppVersion), decision);
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("7.15.2")]
    [InlineData("9.0.0-preview.17")]
    [InlineData("9.0.0-pr.1973.branch.bffb1113")]
    public void Decide_GivesNoneToLibrariesFromBeforeTheFirstRuntimeVersion(string altinnApp)
    {
        RuntimeVersionDecision decision = Decide(FormApp(altinnApp), hasDeploymentFile: false, declared: null);

        Assert.IsType<RuntimeVersionDecision.None>(decision);
    }

    [Fact]
    public void Decide_GivesNoneToAFloatingVersionOfV8()
    {
        RuntimeVersionDecision decision = Decide(FormApp("8.*"), hasDeploymentFile: false, declared: null);

        Assert.IsType<RuntimeVersionDecision.None>(decision);
    }

    [Fact]
    public void Decide_GivesNoneToAV8AppThatGetsTheLibrariesThroughAPackageOfItsOwn()
    {
        AppDescription app = Describe(
            ("App/App.csproj", Project("Dibk.Altinn.App", "2.0.0")),
            ("App/views/Home/Index.cshtml", Index("4.37.0"))
        );

        Assert.IsType<RuntimeVersionDecision.None>(Decide(app, hasDeploymentFile: false, declared: null));
    }

    [Fact]
    public void Decide_GivesNoneToAnAppOfAnotherKindWithoutADeploymentFile()
    {
        AppDescription app = Describe(("Dockerfile", "FROM scratch"));

        Assert.IsType<RuntimeVersionDecision.None>(Decide(app, hasDeploymentFile: false, declared: null));
    }

    [Fact]
    public void Decide_StopsForLibrariesNewerThanTheContract()
    {
        var stopped = Assert.IsType<RuntimeVersionDecision.Stopped>(
            Decide(FormApp("10.0.0"), hasDeploymentFile: false, declared: null)
        );

        Assert.Contains(
            "Altinn.App.Api 10.0.0 implements no runtime version",
            stopped.Reason,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Decide_StopsForAFloatingVersionOfV9()
    {
        var stopped = Assert.IsType<RuntimeVersionDecision.Stopped>(
            Decide(FormApp("9.*"), hasDeploymentFile: false, declared: null)
        );

        Assert.Contains("not one exact version", stopped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_StopsWhenTheLibrariesImplementMoreThanOneAndTheAppSetsNone()
    {
        RuntimeVersionSupport[] contract = [Support(9, "9.0.0", "11.0.0"), Support(10, "10.0.0", "12.0.0")];

        var stopped = Assert.IsType<RuntimeVersionDecision.Stopped>(
            RuntimeVersionDecision.Decide(FormApp("10.1.0"), hasDeploymentFile: true, declared: null, contract)
        );

        Assert.Contains("implements runtime versions 9 and 10", stopped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_TakesTheOneTheAppSetsOfThoseItsLibrariesImplement()
    {
        RuntimeVersionSupport[] contract = [Support(9, "9.0.0", "11.0.0"), Support(10, "10.0.0", "12.0.0")];

        RuntimeVersionDecision decision = RuntimeVersionDecision.Decide(
            FormApp("10.1.0"),
            hasDeploymentFile: true,
            declared: _nine,
            contract
        );

        Assert.Equal(new RuntimeVersionDecision.Decided(_nine, DecidedBy.DeploymentFile), decision);
    }

    [Fact]
    public void Decide_TakesTheRuntimeVersionTheAppSetsWhenItsLibrariesImplementIt()
    {
        RuntimeVersionDecision decision = Decide(FormApp("9.1.0"), hasDeploymentFile: true, declared: _nine);

        Assert.Equal(new RuntimeVersionDecision.Decided(_nine, DecidedBy.DeploymentFile), decision);
    }

    [Theory]
    [InlineData("8.11.0", "implements no runtime version")]
    [InlineData("9.0.0-preview.10", "implements no runtime version")]
    public void Decide_StopsWhenTheAppSetsARuntimeVersionItsLibrariesDoNotImplement(string altinnApp, string reason)
    {
        var stopped = Assert.IsType<RuntimeVersionDecision.Stopped>(
            Decide(FormApp(altinnApp), hasDeploymentFile: true, declared: _nine)
        );

        Assert.Contains(reason, stopped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_StopsWhenTheAppSetsARuntimeVersionThatDoesNotExist()
    {
        var stopped = Assert.IsType<RuntimeVersionDecision.Stopped>(
            Decide(FormApp("9.0.0"), hasDeploymentFile: true, declared: _ten)
        );

        Assert.Contains("not a runtime version. The runtime versions are 9.", stopped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_StopsWhenAFormAppSetsARuntimeVersionAndItsLibrariesCannotBeRead()
    {
        AppDescription app = Describe(("App/App.csproj", Project("Altinn.App.Api", "$(AltinnVersion)")));

        Assert.IsType<RuntimeVersionDecision.Stopped>(Decide(app, hasDeploymentFile: true, declared: _nine));
    }

    [Fact]
    public void Decide_TakesTheRuntimeVersionAnAppOfAnotherKindSets()
    {
        AppDescription app = Describe(("Dockerfile", "FROM scratch"));

        RuntimeVersionDecision decision = Decide(app, hasDeploymentFile: true, declared: _nine);

        Assert.Equal(new RuntimeVersionDecision.Decided(_nine, DecidedBy.DeploymentFile), decision);
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData(null)]
    public void Decide_StopsForADeploymentFileWithoutARuntimeVersion(string? altinnApp)
    {
        AppDescription app = altinnApp is null ? Describe(("Dockerfile", "FROM scratch")) : FormApp(altinnApp);

        var stopped = Assert.IsType<RuntimeVersionDecision.Stopped>(
            Decide(app, hasDeploymentFile: true, declared: null)
        );

        Assert.Contains("does not set spec.runtimeVersion", stopped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_RefusesARuntimeVersionWithoutADeploymentFile()
    {
        Assert.Throws<ArgumentException>(() => Decide(FormApp("9.0.0"), hasDeploymentFile: false, declared: _nine));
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
        Assert.Throws<ArgumentException>(() => Support(9, "10.0.0", "10.0.0"));
    }

    private static RuntimeVersionDecision Decide(
        AppDescription app,
        bool hasDeploymentFile,
        RuntimeVersion? declared
    ) => RuntimeVersionDecision.Decide(app, hasDeploymentFile, declared, _contract);

    private static RuntimeVersion Version(int number) =>
        RuntimeVersion.TryCreate(number, out RuntimeVersion version) ? version : throw new ArgumentException(null);

    private static RuntimeVersionSupport Support(int version, string from, string before) =>
        RuntimeVersionSupport.Create(Version(version), Semantic(from), Semantic(before));

    private static SemanticVersion Semantic(string value) =>
        SemanticVersion.TryParse(value, out SemanticVersion? version) ? version : throw new ArgumentException(value);

    private static AppDescription FormApp(string altinnApp) =>
        Describe(("App/App.csproj", Project("Altinn.App.Api", altinnApp)));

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
