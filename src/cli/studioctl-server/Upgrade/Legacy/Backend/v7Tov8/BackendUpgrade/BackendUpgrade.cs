using Altinn.Studio.Cli.Upgrade.Legacy.Backend.v7Tov8.CodeRewriters;
using Altinn.Studio.Cli.Upgrade.Legacy.Backend.v7Tov8.DockerfileRewriters;
using Altinn.Studio.Cli.Upgrade.Legacy.Backend.v7Tov8.ProcessRewriter;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Platform;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

namespace Altinn.Studio.Cli.Upgrade.Legacy.Backend.v7Tov8.BackendUpgrade;

internal sealed record BackendUpgradeOptions(
    string ProjectFolder,
    string ProjectFile,
    string ProcessFile,
    string AppSettingsFolder,
    string TargetVersion,
    string TargetFramework,
    bool SkipCodeUpgrade,
    bool SkipProcessUpgrade,
    bool SkipCsprojUpgrade,
    bool SkipDockerfileUpgrade,
    bool SkipAppSettingsUpgrade,
    TextWriter Output,
    TextWriter Error,
    CancellationToken CancellationToken
);

internal sealed class BackendUpgrade(BackendUpgradeOptions options)
{
    internal static Task<int> RunAsync(BackendUpgradeOptions options) => new BackendUpgrade(options).Run();

    private async Task<int> Run()
    {
        var projectFolder = options.ProjectFolder;
        if (!Directory.Exists(projectFolder))
            return WriteError($"Project folder does not exist: {projectFolder}");

        FileAttributes attr = File.GetAttributes(projectFolder);
        if ((attr & FileAttributes.Directory) != FileAttributes.Directory)
            return WriteError($"Project folder is not a directory: {projectFolder}");

        var projectFile = Path.Combine(projectFolder, options.ProjectFile);
        var processFile = Path.Combine(projectFolder, options.ProcessFile);
        var appSettingsFolder = Path.Combine(projectFolder, options.AppSettingsFolder);

        if (!File.Exists(projectFile))
            return WriteError($"Project file does not exist: {projectFile}");

        if (!ProjectChecks.ProjectChecks.SupportedSourceVersion(projectFile, options.TargetVersion))
            return WriteError(
                $"The backend upgrade requires an Altinn.App.Api reference in {projectFile}. "
                    + $"Altinn.App.Api and Altinn.App.Core versions must be pinned between 7.0.0 and {options.TargetVersion}.",
                exitCode: 2
            );

        var dockerFile = Path.Combine(projectFolder, AppPaths.Dockerfile);
        if (!options.SkipDockerfileUpgrade && !File.Exists(dockerFile))
            return WriteError($"Dockerfile does not exist: {dockerFile}");
        if (!options.SkipProcessUpgrade && !File.Exists(processFile))
            return WriteError($"Process file does not exist: {processFile}");
        if (!options.SkipAppSettingsUpgrade)
        {
            if (!Directory.Exists(appSettingsFolder))
                return WriteError($"App settings folder does not exist: {appSettingsFolder}");

            if (!Directory.EnumerateFiles(appSettingsFolder, AppPaths.AppSettingsFilePattern).Any())
                return WriteError($"No appsettings*.json files found in {appSettingsFolder}");
        }

        var returnCode = 0;
        options.CancellationToken.ThrowIfCancellationRequested();
        if (!options.SkipCodeUpgrade)
            returnCode = await UpgradeCode(projectFile);

        options.CancellationToken.ThrowIfCancellationRequested();
        if (!options.SkipCsprojUpgrade && returnCode == 0)
            returnCode = await UpgradeProjectFile(projectFile, options.TargetVersion, options.TargetFramework);

        options.CancellationToken.ThrowIfCancellationRequested();
        if (!options.SkipDockerfileUpgrade && returnCode == 0)
            returnCode = await UpgradeDockerfile(dockerFile, options.TargetFramework);

        options.CancellationToken.ThrowIfCancellationRequested();
        if (!options.SkipProcessUpgrade && returnCode == 0)
            returnCode = await UpgradeProcess(processFile);

        options.CancellationToken.ThrowIfCancellationRequested();
        if (!options.SkipAppSettingsUpgrade && returnCode == 0)
            returnCode = await UpgradeAppSettings(appSettingsFolder);

        return returnCode;
    }

    private async Task<int> UpgradeProjectFile(string projectFile, string targetVersion, string targetFramework)
    {
        await options.Output.WriteLineAsync("Trying to upgrade nuget versions in project file");
        var rewriter = new ProjectFileRewriter(projectFile);
        rewriter.Upgrade(targetVersion, targetFramework);
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(options.CancellationToken));
        await options.Output.WriteLineAsync("Nuget versions upgraded");
        return 0;
    }

    private async Task<int> UpgradeDockerfile(string dockerFile, string targetFramework)
    {
        await options.Output.WriteLineAsync("Trying to upgrade dockerfile");
        var rewriter = new DockerfileRewriter(dockerFile, targetFramework);
        await rewriter.Upgrade();
        await options.Output.WriteLineAsync("Dockerfile upgraded");
        return 0;
    }

    private async Task<int> UpgradeCode(string projectFile)
    {
        await options.Output.WriteLineAsync("Trying to upgrade references and using in code");

        var projectDir = Path.GetDirectoryName(projectFile);
        if (projectDir is not null && !File.Exists(Path.Combine(projectDir, "obj", "project.assets.json")))
        {
            try
            {
                await DotnetRestore.Run(
                    options.ProjectFolder,
                    projectFile,
                    configuration: null,
                    options.CancellationToken
                );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort restore inside the scratch workspace: if offline or without feeds,
                // keep going so Roslyn still runs whatever syntax and partial semantic rewrites it can.
            }
        }

        MSBuildRegistration.EnsureRegistered();
        using var workspace = MSBuildWorkspace.Create();
        var project = await workspace.OpenProjectAsync(projectFile);
        var comp = await project.GetCompilationAsync();
        if (comp is null)
        {
            await options.Error.WriteLineAsync("Could not get compilation");
            return 1;
        }
        foreach (var sourceTree in comp.SyntaxTrees)
        {
            SemanticModel sm = comp.GetSemanticModel(sourceTree);
            TypesRewriter rewriter = new(sm, options.Output);
            SyntaxNode newSource = rewriter.Visit(await sourceTree.GetRootAsync());
            if (newSource != await sourceTree.GetRootAsync())
            {
                await File.WriteAllTextAsync(sourceTree.FilePath, newSource.ToFullString());
            }

            UsingRewriter usingRewriter = new();
            var newUsingSource = usingRewriter.Visit(newSource);
            if (newUsingSource != newSource)
            {
                await File.WriteAllTextAsync(sourceTree.FilePath, newUsingSource.ToFullString());
            }

            DataProcessorRewriter dataProcessorRewriter = new();
            var dataProcessorSource = dataProcessorRewriter.Visit(newUsingSource);
            if (dataProcessorSource != newUsingSource)
            {
                await File.WriteAllTextAsync(sourceTree.FilePath, dataProcessorSource.ToFullString());
            }

            if (
                sourceTree.FilePath.Contains("/models/", StringComparison.InvariantCultureIgnoreCase)
                || sourceTree.FilePath.Contains("\\models\\", StringComparison.InvariantCultureIgnoreCase)
            )
            {
                // Find all classes that are used in a List
                var classNamesInList = dataProcessorSource
                    .DescendantNodes()
                    .OfType<PropertyDeclarationSyntax>()
                    .Where(p => p is { Type: GenericNameSyntax { Identifier.ValueText: "List" } })
                    .Select(p =>
                        ((GenericNameSyntax)p.Type)
                            .TypeArgumentList.Arguments.OfType<IdentifierNameSyntax>()
                            .FirstOrDefault()
                            ?.Identifier.ValueText
                    )
                    .OfType<string>()
                    .ToList();

                var rowIdRewriter = new ModelRewriter(classNamesInList);
                var rowIdSource = rowIdRewriter.Visit(dataProcessorSource);
                if (rowIdSource != dataProcessorSource)
                {
                    await File.WriteAllTextAsync(sourceTree.FilePath, rowIdSource.ToFullString());
                }
            }
        }

        await options.Output.WriteLineAsync("References and using upgraded");
        return 0;
    }

    private async Task<int> UpgradeProcess(string processFile)
    {
        await options.Output.WriteLineAsync("Trying to upgrade process file");
        ProcessUpgrader parser = new(processFile);
        parser.Upgrade();
        await parser.Write();
        var warnings = parser.GetWarnings();
        foreach (var warning in warnings)
        {
            await options.Output.WriteLineAsync(warning);
        }

        await options.Output.WriteLineAsync(
            warnings.Any()
                ? "Process file upgraded with warnings. Review the warnings above and make sure that the process file is still valid."
                : "Process file upgraded"
        );

        return 0;
    }

    private async Task<int> UpgradeAppSettings(string appSettingsFolder)
    {
        await options.Output.WriteLineAsync("Trying to upgrade appsettings*.json files");
        AppSettingsRewriter.AppSettingsRewriter rewriter = new(appSettingsFolder);
        rewriter.Upgrade();
        await rewriter.Write();
        var warnings = rewriter.GetWarnings();
        foreach (var warning in warnings)
        {
            await options.Output.WriteLineAsync(warning);
        }

        await options.Output.WriteLineAsync(
            warnings.Any()
                ? "AppSettings files upgraded with warnings. Review the warnings above and make sure that the appsettings files are still valid."
                : "AppSettings files upgraded"
        );

        return 0;
    }

    private int WriteError(string message, int exitCode = 1)
    {
        options.Error.WriteLine(message);
        return exitCode;
    }
}
