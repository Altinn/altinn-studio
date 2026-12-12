using Altinn.Studio.StudioctlServer.Upgrades;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal sealed class AppUpgradeService : IDisposable
{
    internal const string MinimumV9SdkVersion = UpgradeEngine.MinimumV9SdkVersion;
    private readonly SemaphoreSlim _upgradeLock = new(1, 1);
    private readonly UpgradeEngine _engine;

    public AppUpgradeService() => _engine = new UpgradeEngine();

    internal AppUpgradeService(Func<string, string, CancellationToken, Task<string?>> findSdkProblem) =>
        _engine = new UpgradeEngine(findSdkProblem);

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

        if (UpgradeKinds.Target(request.Kind) is not { } target)
            return AppUpgradeResult.Invalid($"unsupported upgrade kind: {request.Kind}");

        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return run.Refuse("checkout.missing", $"projectFolder does not exist: {projectFolder}");

        if (run.Preview && (request.Kind != UpgradeKinds.V9 || request.ConvertPackageReferences))
            return AppUpgradeResult.Invalid("Preview requires a standalone v9 upgrade.");

        run.Activity(new("Inspect", "Waiting for the upgrade service"));
        await _upgradeLock.WaitAsync(cancellationToken);
        try
        {
            var upgrade = new UpgradeRequest(
                projectFolder,
                target,
                request.StudioRoot,
                request.ConvertPackageReferences
            );
            return await ExecuteAsync(upgrade, request.AllowDirty, run, cancellationToken);
        }
        finally
        {
            _upgradeLock.Release();
        }
    }

    private async Task<AppUpgradeResult> ExecuteAsync(
        UpgradeRequest request,
        bool allowDirty,
        UpgradeRun run,
        CancellationToken cancellationToken
    )
    {
        var projectFolder = request.ProjectFolder;
        var phase = "planning";
        try
        {
            if (!run.Preview && !allowDirty && !GitOperations.IsWorkingTreeClean(projectFolder, out var gitError))
                return run.Refuse(
                    gitError is null ? "checkout.dirty" : "checkout.statusFailed",
                    gitError is null
                        ? "The git repository has local changes. Commit or stash them before upgrading or run with --allow-dirty to ignore the check."
                        : $"Could not determine whether the git repository has local changes: {gitError}. Fix the repository before upgrading."
                );

            using var plan = await _engine.Plan(request, run.Activity, cancellationToken);
            if (plan.Outcome == UpgradeOutcome.Refused)
                return run.Refuse("sdk.unavailable", plan.Error);

            var publish = !run.Preview && plan.CanApply && plan.Changes.Count > 0;
            try
            {
                if (publish)
                {
                    phase = "apply";
                    run.Activity(new("Apply", "Applying verified changes"));
                    // This host publishes immediately. Leave unrelated concurrent edits alone.
                    plan.Apply(UpgradeValidation.Destinations, cancellationToken: cancellationToken);
                }
            }
            finally
            {
                run.Record(plan);
            }

            if (publish && !allowDirty)
            {
                phase = "staging";
                run.Stage(projectFolder);
            }
            return run.Finish(plan.Outcome);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return run.Finish(UpgradeOutcome.Failed, ex.Message, new UpgradeCheck(phase, "failed"));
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

    public static UpgradeTarget? Target(string kind) =>
        kind switch
        {
            FrontendV4 => UpgradeTarget.FrontendV4,
            BackendV8 => UpgradeTarget.BackendV8,
            V9 => UpgradeTarget.V9,
            _ => null,
        };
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
}
