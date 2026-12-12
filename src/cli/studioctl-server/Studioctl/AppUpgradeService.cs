using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal sealed class AppUpgradeService : IDisposable
{
    internal const string MinimumV9SdkVersion = "11.0.100";
    private readonly SemaphoreSlim _upgradeLock = new(1, 1);
    private readonly Func<string, string, CancellationToken, Task<string?>> _findSdkProblem;

    public AppUpgradeService()
        : this(V9SdkRequirement.FindProblem) { }

    internal AppUpgradeService(Func<string, string, CancellationToken, Task<string?>> findSdkProblem)
    {
        _findSdkProblem = findSdkProblem;
    }

    public Task<AppUpgradeResult> RunAsync(AppUpgradeRequest request, CancellationToken cancellationToken) =>
        RunAsync(request, new UpgradeRun(request.Kind, preview: false), cancellationToken);

    internal async Task<AppUpgradeResult> RunAsync(
        AppUpgradeRequest request,
        UpgradeRun run,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(request.Kind))
            return AppUpgradeResult.Invalid("upgrade kind is required");

        if (string.IsNullOrWhiteSpace(request.ProjectFolder))
            return AppUpgradeResult.Invalid("projectFolder is required");

        if (!UpgradeKinds.IsSupported(request.Kind))
            return AppUpgradeResult.Invalid($"unsupported upgrade kind: {request.Kind}");

        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return AppUpgradeResult.Invalid($"projectFolder does not exist: {projectFolder}");

        if (run.Preview && (request.Kind != UpgradeKinds.V9 || request.ConvertPackageReferences))
            return AppUpgradeResult.Invalid("Preview requires a standalone v9 upgrade.");

        run.Activity("Waiting for the upgrade service");
        await _upgradeLock.WaitAsync(cancellationToken);
        try
        {
            return await ExecuteAsync(request with { ProjectFolder = projectFolder }, run, cancellationToken);
        }
        finally
        {
            _upgradeLock.Release();
        }
    }

    private async Task<AppUpgradeResult> ExecuteAsync(
        AppUpgradeRequest request,
        UpgradeRun run,
        CancellationToken cancellationToken
    )
    {
        var projectFolder = request.ProjectFolder;
        try
        {
            if (
                !run.Preview
                && !request.AllowDirty
                && !GitOperations.IsWorkingTreeClean(projectFolder, out var gitError)
            )
                return AppUpgradeResult.Invalid(
                    gitError is null
                        ? "The git repository has local changes. Commit or stash them before upgrading or run with --allow-dirty to ignore the check."
                        : $"Could not determine whether the git repository has local changes: {gitError}. Fix the repository before upgrading."
                );

            run.Activity("Checking the app and SDK");
            if (request.Kind == UpgradeKinds.V9)
            {
                var project = Path.Combine(projectFolder, UpgradePlanner.DefaultProjectFile);
                if (!File.Exists(project))
                    throw new FileNotFoundException($"Project file does not exist: {project}");

                // SDK selection can differ between the upgrade and the directory used by studioctl run.
                foreach (var directory in new[] { projectFolder, Path.GetDirectoryName(project) ?? projectFolder })
                {
                    if (await _findSdkProblem(directory, MinimumV9SdkVersion, cancellationToken) is { } problem)
                        return AppUpgradeResult.Invalid(problem);
                }
            }

            run.Activity("Copying working files");
            using var workspace = UpgradeWorkspace.Create(projectFolder, cancellationToken);
            run.Start(workspace);
            var (code, candidate) = await UpgradePlanner.PrepareAsync(request, workspace, run, cancellationToken);
            run.Candidate = candidate;
            if (!run.Preview && candidate is { Changes.Count: > 0 })
            {
                run.Phase("Apply");
                run.Activity("Applying verified changes");
                workspace.Apply(candidate, cancellationToken);
                if (!request.AllowDirty)
                {
                    run.Phase("Finish");
                    StageChanges(projectFolder, candidate.Changes, run.Output, run.Error, run.Report);
                }
            }
            return AppUpgradeResult.FromRun(run, code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await run.Error.WriteLineAsync(FileAccessDiagnostics.Describe(ex));
            return AppUpgradeResult.FromRun(run, 1);
        }
    }

    /// <summary>
    /// Stages the upgrade's changes, if it was run in a git repository.
    /// </summary>
    private static void StageChanges(
        string projectFolder,
        IReadOnlyList<UpgradeChange> changes,
        TextWriter output,
        TextWriter error,
        UpgradeReport report
    )
    {
        // keep reporting status to report if has already been used, otherwise report to output.
        using (report.HasSteps ? UpgradeConsole.Use(report, error) : UpgradeConsole.Use(output, error))
        {
            UpgradeConsole.BeginStep("Staging changes");
            GitOperations.StageChanges(projectFolder, changes);
        }
    }

    public void Dispose()
    {
        _upgradeLock.Dispose();
    }
}

internal static class UpgradeKinds
{
    public const string FrontendV4 = "frontend-v4";
    public const string BackendV8 = "backend-v8";
    public const string V9 = "v9";

    public static bool IsSupported(string kind) => kind is FrontendV4 or BackendV8 or V9;
}

internal sealed record AppUpgradeRequest(
    string Kind,
    string ProjectFolder,
    string? StudioRoot,
    bool ConvertPackageReferences,
    bool AllowDirty
);

internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    string Output,
    string Error,
    IReadOnlyList<UpgradeStep> Steps
)
{
    public UpgradeSummary? Summary { get; init; }

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message, "", "", []);

    public static AppUpgradeResult FromRun(UpgradeRun run, int code)
    {
        var steps = run
            .Report.Steps.Select(step =>
                step with
                {
                    Messages = [.. step.Messages.Select(m => m with { Text = run.Relative(m.Text) })],
                }
            )
            .ToList();
        return Completed(code, run.Relative(run.Output.ToString()), run.Relative(run.Error.ToString()), steps) with
        {
            Summary = run.Finish(code),
            Message = !run.Report.CanApply
                ? "Upgrade stopped before application"
                : code switch
                {
                    0 => "upgrade completed",
                    3 => "manual follow-up required",
                    _ => "upgrade failed",
                },
        };
    }

    public static AppUpgradeResult Completed(
        int exitCode,
        string output,
        string error,
        IReadOnlyList<UpgradeStep> steps
    ) =>
        new(
            true,
            exitCode,
            V8Tov9Upgrade.IsError(exitCode) ? "upgrade failed" : "upgrade completed",
            output,
            error,
            steps
        );
}
