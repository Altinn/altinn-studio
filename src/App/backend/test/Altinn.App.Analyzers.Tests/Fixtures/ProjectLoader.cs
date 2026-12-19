#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.App.Analyzers.Tests.Fixtures;

/// <summary>
/// Loads a project into a workspace the way the compiler sees it: MSBuild runs the project's Compile target without
/// running the compiler, and hands back the compiler's command line, which Roslyn parses. The project's references
/// have to be built already, in the configuration this assembly was built in, since they are loaded as assemblies.
/// The test project references them for that reason.
/// </summary>
internal static class ProjectLoader
{
    private static readonly string _configuration =
        typeof(ProjectLoader).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";

    public static async Task<Project> Load(
        AdhocWorkspace workspace,
        string projectFile,
        CancellationToken cancellationToken = default
    )
    {
        projectFile = Path.GetFullPath(projectFile);
        var projectDir = Path.GetDirectoryName(projectFile)!;
        var (name, args) = await GetCompilerArguments(projectFile, projectDir, cancellationToken);
        // The SDK compiler can be newer than the Roslyn these tests load, so a language version this Roslyn does not
        // know yet reads as the latest it knows.
        args = args.Select(arg =>
                arg.StartsWith("/langversion:", StringComparison.OrdinalIgnoreCase)
                && !LanguageVersionFacts.TryParse(arg["/langversion:".Length..], out _)
                    ? "/langversion:latest"
                    : arg
            )
            .ToArray();
        var parsed = CSharpCommandLineParser.Default.Parse(args, projectDir, sdkDirectory: null);
        if (parsed.Errors.Length > 0)
        {
            throw new InvalidOperationException(
                $"Could not read the compiler arguments of {projectFile}: {string.Join("; ", parsed.Errors)}"
            );
        }

        var projectId = ProjectId.CreateNewId(name);
        var loader = new AnalyzerLoader();
        var project = ProjectInfo
            .Create(
                projectId,
                VersionStamp.Create(),
                name,
                parsed.CompilationName ?? name,
                LanguageNames.CSharp,
                filePath: projectFile,
                outputFilePath: parsed.OutputFileName is { } output
                    ? Path.Combine(parsed.OutputDirectory, output)
                    : null,
                compilationOptions: parsed.CompilationOptions,
                parseOptions: parsed.ParseOptions,
                documents: parsed.SourceFiles.Select(file => Document(projectId, file.Path)),
                metadataReferences: parsed.MetadataReferences.Select(reference =>
                    MetadataReference.CreateFromFile(reference.Reference, reference.Properties)
                ),
                analyzerReferences: parsed.AnalyzerReferences.Select(reference => new AnalyzerFileReference(
                    reference.FilePath,
                    loader
                )),
                additionalDocuments: parsed.AdditionalFiles.Select(file => Document(projectId, file.Path))
            )
            .WithAnalyzerConfigDocuments(parsed.AnalyzerConfigPaths.Select(path => Document(projectId, path)));

        return workspace.AddProject(project);
    }

    private static DocumentInfo Document(ProjectId projectId, string path) =>
        DocumentInfo.Create(
            DocumentId.CreateNewId(projectId, path),
            Path.GetFileName(path),
            loader: TextLoader.From(
                TextAndVersion.Create(SourceText.From(File.ReadAllText(path)), VersionStamp.Create(), path)
            ),
            filePath: path
        );

    private static async Task<(string Name, string[] Args)> GetCompilerArguments(
        string projectFile,
        string projectDir,
        CancellationToken cancellationToken
    )
    {
        // DOTNET_HOST_PATH is the dotnet that runs the tests, when they run under the .NET CLI.
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // `dotnet test` passes these to the test process. They point at the SDK that runs the tests and ask for the
        // MSBuild server, so the build below would use that SDK whatever global.json selects for the project.
        foreach (
            var inherited in (string[])
                [
                    "MSBuildExtensionsPath",
                    "MSBuildSDKsPath",
                    "MSBUILD_EXE_PATH",
                    "MSBuildLoadMicrosoftTargetsReadOnly",
                    "MSBUILDUSESERVER",
                ]
        )
        {
            start.Environment.Remove(inherited);
        }
        // Reused MSBuild nodes and the MSBuild server outlive the build. If one held on to its output, reading the
        // output to the end would wait until they exit.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (
            var arg in (string[])
                [
                    "msbuild",
                    projectFile,
                    "-restore",
                    "-nologo",
                    "-nodeReuse:false",
                    // The project's references are loaded from their build output, so they must be the ones built
                    // with this assembly, not whatever another configuration left behind.
                    $"-p:Configuration={_configuration}",
                    "-t:Compile",
                    "-p:DesignTimeBuild=true",
                    "-p:SkipCompilerExecution=true",
                    "-p:ProvideCommandLineArgs=true",
                    "-p:BuildProjectReferences=false",
                    // Makes the Compile target run even when the project is up to date, as design-time builds do.
                    "-p:NonExistentFile=__NonExistentSubDir__/__NonExistentFile__",
                    "-getItem:CscCommandLineArgs",
                    "-getProperty:MSBuildProjectName",
                ]
        )
        {
            start.ArgumentList.Add(arg);
        }

        using var process =
            System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            throw new TimeoutException($"dotnet msbuild {projectFile} did not finish within 5 minutes");
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"dotnet msbuild {projectFile} failed with exit code {process.ExitCode}:\n{await stdout}\n{await stderr}"
            );
        }

        using var json = JsonDocument.Parse(await stdout);
        var name = json.RootElement.GetProperty("Properties").GetProperty("MSBuildProjectName").GetString()!;
        var args = json
            .RootElement.GetProperty("Items")
            .GetProperty("CscCommandLineArgs")
            .EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!)
            .ToArray();
        return (name, args);
    }

    private sealed class AnalyzerLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }

        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }
}
