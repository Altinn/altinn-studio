using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace Altinn.App.Api.Tests.Packaging;

/// <summary>
/// Runs Altinn.App.Api.targets on a project that lists its resolved package assets itself, as the SDK's
/// ResolvePackageAssets does after a restore, so the check is tested without restoring real packages.
/// </summary>
public class AltinnAppApiTargetsTests
{
    private const string Compile = "ResolvedCompileFileDefinitions";
    private const string Runtime = "RuntimeCopyLocalItems";
    private const string ErrorPrefix = "error ALTINNAPP0605: ";

    [Theory]
    [InlineData(Compile, "Altinn.Codelists", "8.0.3")]
    [InlineData(Compile, "Altinn.FileAnalyzers", "8.0.0-rc.1")]
    [InlineData(Runtime, "Altinn.FileAnalyzers", "8.0.0")]
    [InlineData(Compile, "Altinn.Codelists", "9.0.0-preview.1")]
    public async Task ReleaseThatDoesNotWorkWithV9_FailsTheBuild(string assetType, string packageId, string version)
    {
        var (exitCode, errors) = await Build(isAltinnApp: true, (assetType, packageId, version));

        Assert.NotEqual(0, exitCode);
        var error = Assert.Single(errors);
        Assert.StartsWith($"{packageId} {version} does not work with version 9", error);
    }

    [Fact]
    public async Task EveryV8Release_IsReportedOnce()
    {
        var (exitCode, errors) = await Build(
            isAltinnApp: true,
            (Compile, "Altinn.Codelists", "8.0.3"),
            (Runtime, "Altinn.Codelists", "8.0.3"),
            (Runtime, "Altinn.FileAnalyzers", "8.0.0")
        );

        Assert.NotEqual(0, exitCode);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, error => error.StartsWith("Altinn.Codelists 8.0.3 ", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Altinn.FileAnalyzers 8.0.0 ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "9.0.0-preview.2", "9.0.0-preview.1")]
    [InlineData(false, "8.0.3", "8.0.0")]
    public async Task ReleasesThatWorkWithV9OrAProjectThatIsNotAnApp_Build(
        bool isAltinnApp,
        string codelistsVersion,
        string fileAnalyzersVersion
    )
    {
        var (exitCode, errors) = await Build(
            isAltinnApp,
            (Compile, "Altinn.Codelists", codelistsVersion),
            (Runtime, "Altinn.FileAnalyzers", fileAnalyzersVersion),
            (Compile, "Other.Package", "1.0.0")
        );

        Assert.Empty(errors);
        Assert.Equal(0, exitCode);
    }

    private static async Task<(int ExitCode, List<string> Errors)> Build(
        bool isAltinnApp,
        params (string AssetType, string PackageId, string Version)[] assets
    )
    {
        var directory = Directory.CreateTempSubdirectory("altinn-app-api-targets-");
        try
        {
            var projectFile = Path.Join(directory.FullName, "App.proj");
            var logFile = Path.Join(directory.FullName, "errors.log");
            new XElement(
                "Project",
                new XElement("PropertyGroup", new XElement("IsAltinnApp", isAltinnApp ? "true" : "false")),
                new XElement(
                    "ItemGroup",
                    assets.Select(asset => new XElement(
                        asset.AssetType,
                        new XAttribute("Include", $"{asset.PackageId}/{asset.Version}/{asset.PackageId}.dll"),
                        new XAttribute("NuGetPackageId", asset.PackageId),
                        new XAttribute("NuGetPackageVersion", asset.Version)
                    ))
                ),
                new XElement("Target", new XAttribute("Name", "ResolvePackageAssets")),
                new XElement("Import", new XAttribute("Project", TargetsFile()))
            ).Save(projectFile);

            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = directory.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (
                var argument in new[]
                {
                    "msbuild",
                    projectFile,
                    "-t:ResolvePackageAssets",
                    "-nologo",
                    "-nodeReuse:false",
                    "-noConsoleLogger",
                    $"-flp:LogFile={logFile};ErrorsOnly;NoSummary",
                }
            )
                startInfo.ArgumentList.Add(argument);

            using var process =
                System.Diagnostics.Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start dotnet msbuild.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var output = await stdout + await stderr;

            var log = (File.Exists(logFile) ? await File.ReadAllLinesAsync(logFile) : [])
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();
            Assert.True(
                log.All(line => line.Contains(ErrorPrefix, StringComparison.Ordinal))
                    && (process.ExitCode == 0 || log.Count > 0),
                string.Join('\n', log) + output
            );

            var errors = log.Select(line =>
                    line[(line.IndexOf(ErrorPrefix, StringComparison.Ordinal) + ErrorPrefix.Length)..]
                )
                .ToList();
            return (process.ExitCode, errors);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string TargetsFile([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(
            Path.Join(Path.GetDirectoryName(testFile), "../../../src/Altinn.App.Api/packaging/Altinn.App.Api.targets")
        );
}
