using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Altinn.Studio.AppContract.Tests;

public sealed class ImageLabelsTests : IDisposable
{
    private const string RuntimeVersionLabel = "studio.altinn.app-runtime.version";
    private const string AltinnAppVersionLabel = "studio.altinn.altinn-app.version";
    private const string DeploymentHeader = "apiVersion: altinn.studio/v1\nkind: App\n";

    private readonly string _app = Directory.CreateTempSubdirectory("app-contract-tests-").FullName;

    public void Dispose() => Directory.Delete(_app, recursive: true);

    [Fact]
    public void Decide_RecordsOnlyTheLibrariesOfAV8App()
    {
        WriteProject("8.11.0");

        Assert.Equal(new Dictionary<string, string> { [AltinnAppVersionLabel] = "8.11.0" }, Labels());
    }

    [Fact]
    public void Decide_RecordsTheRuntimeVersionOfAV9App()
    {
        WriteProject("9.0.0");

        Assert.Equal(
            new Dictionary<string, string> { [AltinnAppVersionLabel] = "9.0.0", [RuntimeVersionLabel] = "9" },
            Labels()
        );
    }

    [Fact]
    public void Decide_GivesAPreviewOfV9RuntimeVersion9()
    {
        WriteProject("9.0.0-preview.10");

        Assert.Equal(
            new Dictionary<string, string>
            {
                [AltinnAppVersionLabel] = "9.0.0-preview.10",
                [RuntimeVersionLabel] = "9",
            },
            Labels()
        );
    }

    [Fact]
    public void Decide_RecordsNothingForAnAppOfAnotherKind()
    {
        Write("Dockerfile", "FROM scratch");

        Assert.Empty(Labels());
    }

    [Fact]
    public void Decide_RecordsTheRuntimeVersionAnAppOfAnotherKindSets()
    {
        Write("Dockerfile", "FROM scratch");
        Write("deployment/app.yaml", DeploymentHeader + "spec:\n  runtimeVersion: 9\n");

        Assert.Equal(new Dictionary<string, string> { [RuntimeVersionLabel] = "9" }, Labels());
    }

    [Fact]
    public void Decide_ReadsTheProjectFromTheAppFolderAndIgnoresBuildOutput()
    {
        WriteProject("9.0.0");
        Write("App/obj/project.assets.json", "{}");
        Write("App/bin/Release/App.csproj", Project("8.0.0"));

        Assert.Equal("9", Labels()[RuntimeVersionLabel]);
    }

    [Fact]
    public void Decide_StopsForAnInvalidDeploymentFile()
    {
        WriteProject("9.0.0");
        Write("deployment/app.yaml", DeploymentHeader + "spec:\n  replicaCount: 2\n");

        var stopped = Assert.IsType<ImageLabelsResult.Stopped>(Decide());

        Assert.Equal("deployment/app.yaml is not valid.", stopped.Reason);
        Assert.Single(stopped.Details);
    }

    [Fact]
    public void Decide_StopsForAV8AppWithADeploymentFile()
    {
        WriteProject("8.11.0");
        Write("deployment/app.yaml", DeploymentHeader);

        Assert.IsType<ImageLabelsResult.Stopped>(Decide());
    }

    [Fact]
    public void Decide_StopsForLibrariesTheContractDoesNotKnow()
    {
        WriteProject("10.0.0");

        Assert.IsType<ImageLabelsResult.Stopped>(Decide());
    }

    private ImageLabelsResult Decide() => ImageLabels.Decide(AppContractFile.Load(), new AppDirectory(_app));

    private Dictionary<string, string> Labels() =>
        new(Assert.IsType<ImageLabelsResult.Decided>(Decide()).Labels, StringComparer.Ordinal);

    private void WriteProject(string altinnApp) => Write("App/App.csproj", Project(altinnApp));

    private void Write(string relativePath, string content)
    {
        string path = Path.Join(_app, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Project(string altinnApp) =>
        $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{altinnApp}" />
              </ItemGroup>
            </Project>
            """;
}
