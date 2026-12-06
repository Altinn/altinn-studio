using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Models;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class ReleaseAcceptorTests
{
    private const string Org = "ttd";
    private const string App = "app";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string DeploymentHeader = "apiVersion: altinn.studio/v1\nkind: App\n";
    private readonly Dictionary<string, long> _sizes = new(StringComparer.Ordinal);

    private static readonly AppContract Contract = Altinn.Studio.Common.AppContractResources.Read(
        typeof(ReleaseAcceptor).Assembly
    );

    private readonly Mock<IGiteaClient> _gitea = new();
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public ReleaseAcceptorTests()
    {
        _gitea
            .Setup(g => g.GetTreeAsync(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                [
                    .. _files.Keys.Select(path => new GiteaTreeEntry
                    {
                        Path = path,
                        Type = "blob",
                        Size = _sizes.GetValueOrDefault(path, 100),
                    }),
                ]
            );
        _gitea
            .Setup(g => g.GetFileAsync(Org, App, It.IsAny<string>(), Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (string _, string _, string path, string _, CancellationToken _) =>
                    new FileSystemObject
                    {
                        Content = Convert.ToBase64String(Encoding.UTF8.GetBytes(_files[Uri.UnescapeDataString(path)])),
                    }
            );
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public async Task Accept_GivesAnAppFromBeforeTheContractAReleaseWithoutRuntimeVersion(string libraryVersion)
    {
        _files["App/App.csproj"] = Project(libraryVersion);

        var version = Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(await Accept());

        Assert.Equal(libraryVersion, version.LibraryVersion?.Value);
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.0.0-rc.1")]
    public async Task Accept_GivesAV9AppRuntimeVersion9(string libraryVersion)
    {
        _files["App/App.csproj"] = Project(libraryVersion);

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
        Assert.Equal(libraryVersion, version.LibraryVersion?.Value);
        Assert.Equal("""{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}""", version.Spec.Record());
    }

    [Fact]
    public async Task Accept_RecordsTheSpecOfAV9App()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] =
            DeploymentHeader + "spec:\n  scaling:\n    horizontal:\n      fixed:\n        replicas: 2\n";

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2}}}}}""",
            version.Spec.Record()
        );
    }

    [Fact]
    public async Task Accept_GivesAnAppOfAnotherKindTheRuntimeVersionItSets()
    {
        _files["Dockerfile"] = "FROM scratch";
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  runtimeVersion: 9\n";

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
        Assert.Null(version.LibraryVersion?.Value);
        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"runtimeVersion":9}}""",
            version.Spec.Record()
        );
    }

    [Fact]
    public async Task Accept_ReadsOnlyTheFilesTheAppModelNeeds()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["App/models/model.cs"] = "class Model {}";

        await Accept();

        _gitea.Verify(
            g => g.GetFileAsync(Org, App, "App/models/model.cs", Commit, It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Accept_StopsForAnInvalidDeploymentFile()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  replicaCount: 2\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("UnknownField", problem.Kind);
        Assert.Equal("/spec/replicaCount", problem.Path);
        Assert.Equal("replicaCount", problem.Values["name"]);
    }

    [Fact]
    public async Task Accept_StopsWhenAFormAppSetsARuntimeVersion()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  runtimeVersion: 9\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.RuntimeVersionUnclear, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("SetByFormsApp", problem.Kind);
        Assert.Equal(9, problem.Values["runtimeVersion"]);
    }

    [Fact]
    public async Task Accept_RefusesADeploymentFileTooLargeToRead()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader;
        _sizes["deployment/app.yaml"] = 5 << 20;

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("FileTooLarge", problem.Kind);
        Assert.Equal("deployment/app.yaml", problem.Values["file"]);
        Assert.Equal(4L, problem.Values["maxMebibytes"]);
    }

    [Fact]
    public async Task Accept_SkipsLargeFilesTheAppModelDoesNotNeed()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["App/wwwroot/video.mp4"] = string.Empty;
        _sizes["App/wwwroot/video.mp4"] = 50 << 20;

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
    }

    [Fact]
    public async Task Accept_EscapesThePathOfEachFileItReads()
    {
        _files["App/App#1.csproj"] = Project("9.0.0");

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
        _gitea.Verify(g => g.GetFileAsync(Org, App, "App/App%231.csproj", Commit, It.IsAny<CancellationToken>()));
    }

    private Task<AcceptedRelease> Accept() =>
        new ReleaseAcceptor(_gitea.Object, Contract).Accept(Org, App, Commit, CancellationToken.None);

    private static string Project(string libraryVersion) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{libraryVersion}\" /></ItemGroup></Project>";
}
