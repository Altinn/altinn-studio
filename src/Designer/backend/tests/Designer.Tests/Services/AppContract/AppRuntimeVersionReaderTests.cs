using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Implementation.AppContract;
using Moq;
using Xunit;

namespace Designer.Tests.Services.AppContract;

public class AppRuntimeVersionReaderTests
{
    private const string Org = "ttd";
    private const string App = "app";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string DeploymentHeader = "apiVersion: altinn.studio/v1\nkind: App\n";

    private readonly Mock<IGiteaClient> _gitea = new();
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public AppRuntimeVersionReaderTests()
    {
        _gitea
            .Setup(g => g.GetTreeAsync(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                [
                    .. _files.Keys.Select(path => new GiteaTreeEntry
                    {
                        Path = path,
                        Type = "blob",
                        Size = 100,
                    }),
                ]
            );
        _gitea
            .Setup(g => g.GetFileAsync(Org, App, It.IsAny<string>(), Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (string _, string _, string path, string _, CancellationToken _) =>
                    new FileSystemObject { Content = Convert.ToBase64String(Encoding.UTF8.GetBytes(_files[path])) }
            );
    }

    [Fact]
    public async Task ReadAsync_GivesAV8AppNoRuntimeVersion()
    {
        _files["App/App.csproj"] = Project("8.11.0");

        AppRuntimeVersion version = await Read();

        Assert.Null(version.RuntimeVersion);
        Assert.Equal("8.11.0", version.AltinnAppVersion);
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.0.0-preview.10")]
    public async Task ReadAsync_GivesAV9AppRuntimeVersion9(string altinnApp)
    {
        _files["App/App.csproj"] = Project(altinnApp);

        AppRuntimeVersion version = await Read();

        Assert.Equal(9, version.RuntimeVersion?.Number);
        Assert.Equal(altinnApp, version.AltinnAppVersion);
    }

    [Fact]
    public async Task ReadAsync_GivesAnAppOfAnotherKindTheRuntimeVersionItSets()
    {
        _files["Dockerfile"] = "FROM scratch";
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  runtimeVersion: 9\n";

        AppRuntimeVersion version = await Read();

        Assert.Equal(9, version.RuntimeVersion?.Number);
        Assert.Null(version.AltinnAppVersion);
    }

    [Fact]
    public async Task ReadAsync_ReadsOnlyTheFilesTheAppModelNeeds()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["App/models/model.cs"] = "class Model {}";

        await Read();

        _gitea.Verify(
            g => g.GetFileAsync(Org, App, "App/models/model.cs", Commit, It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task ReadAsync_StopsForAnInvalidDeploymentFile()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  replicaCount: 2\n";

        var ex = await Assert.ThrowsAsync<AppRuntimeVersionException>(Read);

        Assert.Equal("deployment/app.yaml is not valid.", ex.Message);
        Assert.Single(ex.Details);
    }

    [Fact]
    public async Task ReadAsync_StopsWhenAV8AppSetsRuntimeVersion9()
    {
        _files["App/App.csproj"] = Project("8.11.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  runtimeVersion: 9\n";

        var ex = await Assert.ThrowsAsync<AppRuntimeVersionException>(Read);

        Assert.Contains("Altinn.App.Api 8.11.0 implements no runtime version", ex.Message);
    }

    private Task<AppRuntimeVersion> Read() =>
        new AppRuntimeVersionReader(_gitea.Object).ReadAsync(Org, App, Commit, CancellationToken.None);

    private static string Project(string altinnApp) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{altinnApp}\" /></ItemGroup></Project>";
}
