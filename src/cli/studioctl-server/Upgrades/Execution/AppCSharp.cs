using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Owns an MSBuild workspace as long as its project is needed for semantic analysis or editing.</summary>
internal sealed class LoadedProject(Project project, IReadOnlyList<string> loadFailures, string? restoreError)
    : IDisposable
{
    public Project Project { get; } = project;
    public IReadOnlyList<string> LoadFailures { get; } = loadFailures;
    public string? RestoreError { get; } = restoreError;

    public void Dispose() => Project.Solution.Workspace.Dispose();
}

/// <summary>Target configurations and their workspaces, retained until post-rewrite simplification finishes.</summary>
internal sealed class AppTarget(IReadOnlyList<Project> projects, string? problem) : IDisposable
{
    public IReadOnlyList<Project> Projects { get; } = projects;
    public string? Problem { get; } = problem;

    public static AppTarget Unavailable(string problem) => new([], problem);

    public void Dispose()
    {
        foreach (var workspace in Projects.Select(project => project.Solution.Workspace).Distinct())
        {
            workspace.Dispose();
        }
    }
}

/// <summary>
/// Lazy Roslyn/MSBuild view of an app project for both phases of an upgrade:
/// hydrating the source compilation before package/framework edits, and hydrating the upgraded target
/// project(s) afterwards for generated type-name simplification.
/// </summary>
internal sealed class AppCSharp(string root, string projectFile)
{
    internal Compilation? SourceCompilation { get; private set; }
    internal string? SourceProblem { get; private set; }

    /// <summary>
    /// Restores and compiles the app against its current packages, validates usability through
    /// <paramref name="validate"/>, records the <c>Semantic analysis</c> step, and retains only
    /// the resulting <see cref="SourceCompilation"/> (disposing the MSBuild workspace immediately).
    /// </summary>
    internal Task<Compilation?> HydrateSource(
        UpgradeReport report,
        Func<Compilation?, IReadOnlyList<string>, string?, CancellationToken, string?> validate,
        CancellationToken cancellationToken
    ) =>
        HydrateSource(
            report,
            async () =>
            {
                using var loaded = await OpenProject(configuration: null, skipRestore: false, cancellationToken);
                var compilation = await loaded.Project.GetCompilationAsync(cancellationToken);
                var problem = validate(compilation, loaded.LoadFailures, loaded.RestoreError, cancellationToken);
                return problem is null ? (compilation, null) : (null, problem);
            },
            cancellationToken
        );

    /// <summary>
    /// Runs <paramref name="hydrate"/> and reports its outcome as the <c>Semantic analysis</c> step of
    /// the current upgrade run. Separated from restore/MSBuild plumbing so reporting is testable offline.
    /// </summary>
    internal async Task<Compilation?> HydrateSource(
        UpgradeReport report,
        Func<Task<(Compilation? Compilation, string? Problem)>> hydrate,
        CancellationToken token = default
    )
    {
        const string id = "csharp.analysis";
        using var activity = report.Start(UpgradePhase.Analyze, UpgradeOperation.CompileSource, token, id);
        var timer = Stopwatch.StartNew();
        Compilation? compilation;
        string? problem;
        try
        {
            (compilation, problem) = await hydrate();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            compilation = null;
            problem = exception.Message;
        }
        timer.Stop();

        SourceCompilation = problem is null ? compilation : null;
        SourceProblem = problem;

        var finding = problem is null
            ? UpgradeFinding.Checked(
                "analysis.semantic",
                $"Compiled the app against its current packages in {timer.Elapsed.TotalSeconds:0.0}s - detection uses exact symbol information."
            )
            : UpgradeFinding.Review(
                "analysis.syntax",
                $"Semantic analysis unavailable after {timer.Elapsed.TotalSeconds:0.0}s - falling back to "
                    + $"syntax-based detection ({problem}). The upgrade still runs; detection may over-report."
            );
        var step = new UpgradeStep(id, "Semantic analysis", new MigrationResult([finding]));
        activity.End(problem is null ? UpgradeActivityState.Completed : UpgradeActivityState.Unavailable, step: step);
        return SourceCompilation;
    }

    /// <summary>
    /// Opens the upgraded project for optional generated type-name simplification. When neither
    /// the project file nor enclosing MSBuild build files condition on <c>Configuration</c> or
    /// custom <c>&lt;Import&gt;</c>s, only <c>Debug</c> is opened and an already-completed restore is reused.
    /// </summary>
    internal Task<AppTarget> HydrateTarget(
        bool alreadyRestored,
        Func<Compilation?, string?, CancellationToken, string?> validate,
        CancellationToken cancellationToken
    )
    {
        var usesConfiguration = UsesConfigurationCondition();
        string[] configurations = usesConfiguration ? ["Debug", "Release"] : ["Debug"];
        var skipRestore = alreadyRestored && !usesConfiguration;
        return HydrateTarget(
            configurations,
            (configuration, token) => OpenProject(configuration, skipRestore, token),
            validate,
            cancellationToken
        );
    }

    internal static async Task<AppTarget> HydrateTarget(
        IReadOnlyList<string> configurations,
        Func<string, CancellationToken, Task<LoadedProject>> openProject,
        Func<Compilation?, string?, CancellationToken, string?> validate,
        CancellationToken cancellationToken
    )
    {
        var loadedProjects = new List<LoadedProject>();
        var completed = false;
        try
        {
            foreach (var configuration in configurations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var loaded = await openProject(configuration, cancellationToken);
                loadedProjects.Add(loaded);
                if (loaded.LoadFailures.Count > 0)
                {
                    return AppTarget.Unavailable($"{configuration}: {loaded.LoadFailures[0]}");
                }
                var compilation = await loaded.Project.GetCompilationAsync(cancellationToken);
                var reason = validate(compilation, loaded.RestoreError, cancellationToken);
                if (reason is not null)
                {
                    return AppTarget.Unavailable($"{configuration}: {reason}");
                }
            }

            completed = true;
            return new AppTarget(loadedProjects.Select(loaded => loaded.Project).ToArray(), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return AppTarget.Unavailable(exception.Message);
        }
        finally
        {
            if (!completed)
            {
                foreach (var loaded in loadedProjects)
                {
                    loaded.Dispose();
                }
            }
        }
    }

    internal async Task<LoadedProject> OpenProject(
        string? configuration,
        bool skipRestore,
        CancellationToken cancellationToken
    )
    {
        var restoreError = skipRestore && HasRestoredAssets() ? null : await Restore(configuration, cancellationToken);
        MSBuildRegistration.EnsureRegistered();

        // The workspace API still needs in-process MSBuild assembly resolution. Actual design-time
        // builds run in its own build host, which selects the project's SDK and can run on a newer
        // runtime than studioctl-server itself.
        // Design-time builds normally omit unresolved assembly references without diagnostics.
        // Name simplification needs a complete reference graph, including unused plain References.
        var properties = new Dictionary<string, string>
        {
            ["ResolveAssemblyReferencesSilent"] = "false",
            ["DesignTimeSilentResolution"] = "false",
            // This build runs in the same private tree as DotnetRestore.
            ["HUSKY"] = "0",
        };
        if (configuration is not null)
        {
            properties["Configuration"] = configuration;
        }
        var workspace = MSBuildWorkspace.Create(properties);
        try
        {
            var loadFailures = new List<string>();
            workspace.RegisterWorkspaceFailedHandler(args =>
            {
                if (args.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
                {
                    loadFailures.Add(args.Diagnostic.Message);
                }
            });

            var project = await workspace.OpenProjectAsync(projectFile, cancellationToken: cancellationToken);
            return new LoadedProject(project, loadFailures, restoreError);
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    internal bool HasRestoredAssets()
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(projectFile, root));
        return directory is not null && File.Exists(Path.Combine(directory, "obj", "project.assets.json"));
    }

    internal bool UsesConfigurationCondition() => UsesConfigurationCondition(root, projectFile);

    /// <summary>
    /// Conservatively checks whether the app project or any enclosing MSBuild build file in the
    /// repository mentions <c>Configuration</c> or custom <c>&lt;Import&gt;</c> elements, meaning
    /// Debug and Release could resolve different references or compile items.
    /// </summary>
    internal static bool UsesConfigurationCondition(string root, string projectFile)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullProject = Path.GetFullPath(projectFile, fullRoot);
        if (!File.Exists(fullProject))
        {
            return true;
        }

        try
        {
            if (MentionsConfigurationOrImport(fullProject))
            {
                return true;
            }

            var directory = Path.GetDirectoryName(fullProject);
            while (directory is not null && IsInsideOrSame(fullRoot, directory))
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    var name = Path.GetFileName(file);
                    if (
                        !name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals("Directory.Build.targets", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals("Directory.Build.rsp", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        continue;
                    }

                    if (MentionsConfigurationOrImport(file))
                    {
                        return true;
                    }
                }

                var parent = Path.GetDirectoryName(directory);
                if (parent == directory)
                {
                    break;
                }
                directory = parent;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool MentionsConfigurationOrImport(string path)
    {
        var content = File.ReadAllText(path);
        return content.Contains("Configuration", StringComparison.OrdinalIgnoreCase)
            || content.Contains("<Import", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInsideOrSame(string root, string directory)
    {
        var relative = Path.GetRelativePath(root, directory);
        return relative == "."
            || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    private async Task<string?> Restore(string? configuration, CancellationToken cancellationToken)
    {
        var (output, exitCode) = await DotnetRestore.Run(root, projectFile, configuration, cancellationToken);
        if (exitCode == 0)
        {
            return null;
        }

        var diagnostic = DotnetRestore.FindError(output);
        return $"dotnet restore exited with {exitCode}{(diagnostic is null ? "" : $": {diagnostic}")}";
    }
}
