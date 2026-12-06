using System;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class ReleaseDecisionTests
{
    private const string SpecHeader = "apiVersion: altinn.studio/v1\nkind: App\n";

    [Fact]
    public void Accept_GivesAV9AppTheDefaultSpecWithoutTheFile()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project("9.0.0"))))
        );

        Assert.Equal(9, release.RuntimeVersion.Number);
        Assert.Equal("9.0.0", release.LibraryVersion?.Value);
        Assert.Equal(AppSpec.Default, release.Spec);
    }

    [Fact]
    public void Accept_GivesAV9AppTheSpecItsFileSets()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(
                Files(
                    ("App/App.csproj", Project("9.0.0")),
                    ("deployment/app.yaml", SpecHeader + "spec:\n  scaling:\n    horizontal:\n      single: {}\n")
                )
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"single":{}}}}}""",
            release.Spec.Record()
        );
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public void Accept_GivesALegacyAppALegacyRelease(string library)
    {
        var release = Assert.IsType<AcceptedRelease.Legacy>(Accepted(Files(("App/App.csproj", Project(library)))));

        Assert.Equal(library, release.LibraryVersion?.Value);
    }

    [Fact]
    public void Accept_GivesNoLibraryVersionForAFloatingReference()
    {
        Assert.Null(Accepted(Files(("App/App.csproj", Project("8.*")))).LibraryVersion);
    }

    [Fact]
    public void Accept_RefusesAnInvalidFileBeforeTheRuntimeVersion()
    {
        ReleaseDecision decision = ReleaseDecision.Accept(
            Files(("App/App.csproj", Project("10.0.0")), ("deployment/app.yaml", SpecHeader + "spec:\n  x: 1\n")),
            TestContract.Value
        );

        var refused = Assert.IsType<ReleaseDecision.RefusedSpec>(decision);
        Assert.Equal("/spec/x", Assert.Single(refused.Problems).Path);
    }

    [Fact]
    public void Accept_RefusesAFileThatIsNotUtf8()
    {
        var files = new ReleaseFiles();
        files.Read(TestAppSource.Path(AppSpec.FilePath), new ReadOnlyMemory<byte>([0x61, 0xff, 0x0a]));

        var refused = Assert.IsType<ReleaseDecision.RefusedSpec>(ReleaseDecision.Accept(files, TestContract.Value));
        Assert.Equal(AppSpecProblemKind.Syntax, Assert.Single(refused.Problems).Kind);
    }

    [Fact]
    public void Accept_RefusesAReleaseWhoseRuntimeVersionIsUnclear()
    {
        ReleaseDecision decision = ReleaseDecision.Accept(
            Files(
                ("App/App.csproj", Project("9.0.0")),
                ("deployment/app.yaml", SpecHeader + "spec:\n  runtimeVersion: 9\n")
            ),
            TestContract.Value
        );

        Assert.Equal(
            RuntimeVersionStopReason.RuntimeVersionInFormsApp,
            Assert.IsType<ReleaseDecision.RefusedRuntimeVersion>(decision).Reason
        );
    }

    [Theory]
    [InlineData("deployment/app.yaml", true)]
    [InlineData("App/App.csproj", true)]
    [InlineData("deployment/App.yaml", false)]
    [InlineData("App/deployment/app.yaml", false)]
    [InlineData("App/models/model.cs", false)]
    public void Files_AcceptOnlyWhatAcceptingReads(string path, bool accepted)
    {
        Assert.Equal(accepted, new ReleaseFiles().Accepts(TestAppSource.Path(path)));
    }

    private static AcceptedRelease Accepted(ReleaseFiles files) =>
        Assert.IsType<ReleaseDecision.Accepted>(ReleaseDecision.Accept(files, TestContract.Value)).Release;

    private static ReleaseFiles Files(params (string Path, string Content)[] files)
    {
        var release = new ReleaseFiles();
        foreach ((string path, string content) in files)
        {
            AppFilePath parsed = TestAppSource.Path(path);
            if (release.Accepts(parsed))
            {
                release.Read(parsed, new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(content)));
            }
        }

        return release;
    }

    private static string Project(string version) =>
        $"<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{version}\" /></ItemGroup></Project>";
}
