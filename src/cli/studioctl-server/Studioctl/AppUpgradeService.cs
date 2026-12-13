using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal sealed class AppUpgradeService : IDisposable
{
    private readonly SemaphoreSlim _upgradeLock = new(1, 1);
    private readonly UpgradeEngine _engine;

    public AppUpgradeService() => _engine = new UpgradeEngine();

    internal AppUpgradeService(Func<string, string, CancellationToken, Task<UpgradeFinding?>> findSdkProblem) =>
        _engine = new UpgradeEngine(findSdkProblem);

    public async Task<AppUpgradeResult> RunAsync(
        AppUpgradeRequest request,
        CancellationToken cancellationToken,
        Action<UpgradeProgress>? progress = null
    )
    {
        if (string.IsNullOrWhiteSpace(request.Kind))
            return AppUpgradeResult.Invalid("upgrade kind is required");

        if (string.IsNullOrWhiteSpace(request.ProjectFolder))
            return AppUpgradeResult.Invalid("projectFolder is required");

        if (UpgradeKinds.Target(request.Kind) is not { } target)
            return AppUpgradeResult.Invalid($"unsupported upgrade kind: {request.Kind}");

        var report = new UpgradeReport(progress);
        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return Refuse(
                target,
                report,
                UpgradeFinding.Failed("checkout.missing", $"projectFolder does not exist: {projectFolder}")
            );

        using var wait = report.Start(UpgradePhase.Inspect, UpgradeOperation.WaitForService, cancellationToken);
        await _upgradeLock.WaitAsync(cancellationToken);
        try
        {
            wait.End();
            var upgrade = new UpgradeRequest(
                projectFolder,
                target,
                request.StudioRoot,
                request.ConvertPackageReferences
            );
            return await ExecuteAsync(upgrade, request.AllowDirty, report, cancellationToken);
        }
        finally
        {
            _upgradeLock.Release();
        }
    }

    private async Task<AppUpgradeResult> ExecuteAsync(
        UpgradeRequest request,
        bool allowDirty,
        UpgradeReport report,
        CancellationToken cancellationToken
    )
    {
        var projectFolder = request.ProjectFolder;
        UpgradePlan? plan = null;
        var staged = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var checkout = report.Start(UpgradePhase.Inspect, UpgradeOperation.CheckCheckout, cancellationToken);
            if (!allowDirty && !GitOperations.IsWorkingTreeClean(projectFolder, out var gitError))
            {
                checkout.End(UpgradeActivityState.Blocked);
                return Refuse(
                    request.Target,
                    report,
                    gitError is null
                        ? UpgradeFinding.Failed(
                            "checkout.dirty",
                            "The git repository has local changes. Commit or stash them before upgrading or run with --allow-dirty to ignore the check."
                        )
                        : UpgradeFinding.Failed(
                            "checkout.statusFailed",
                            $"Could not determine whether the git repository has local changes: {gitError}. Fix the repository before upgrading."
                        )
                );
            }
            checkout.End(allowDirty ? UpgradeActivityState.Skipped : UpgradeActivityState.Completed);
            plan = await _engine.Plan(report, request, cancellationToken);
            if (plan is { Outcome: UpgradeOutcome.Refused, Problem: { } problem })
                return Refuse(request.Target, report, problem, plan);

            if (!plan.CanApply)
            {
                report.Omit(UpgradePhase.Apply, UpgradeOperation.Apply, UpgradeActivityState.NotRun);
                report.Omit(UpgradePhase.Finish, UpgradeOperation.Stage, UpgradeActivityState.NotRun);
                return Finish(plan.Outcome);
            }

            if (
                !allowDirty
                && GitOperations.CheckNewFiles(projectFolder, plan.Changes, cancellationToken) is { } blocked
            )
            {
                report.Omit(UpgradePhase.Apply, UpgradeOperation.Apply, UpgradeActivityState.Blocked);
                report.Omit(UpgradePhase.Finish, UpgradeOperation.Stage, UpgradeActivityState.NotRun);
                return Finish(UpgradeOutcome.Failed, blocked);
            }

            using (var apply = report.Start(UpgradePhase.Apply, UpgradeOperation.Apply, cancellationToken))
            {
                plan.Apply(cancellationToken: cancellationToken);
                apply.End();
            }

            if (allowDirty)
                report.Omit(UpgradePhase.Finish, UpgradeOperation.Stage, UpgradeActivityState.Skipped);
            else
            {
                var staging = Stage(projectFolder, plan.Changes, report, staged, cancellationToken);
                if (staging.IsFailure)
                    return Finish(UpgradeOutcome.Failed, staging);
            }
            return Finish(plan.Outcome);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Finish(UpgradeOutcome.Failed, UpgradeFinding.Failed("checkout.publicationFailed", ex.Message));
        }
        finally
        {
            plan?.Dispose();
        }

        AppUpgradeResult Finish(UpgradeOutcome outcome, UpgradeFinding? problem = null) =>
            AppUpgradeResult.From(
                new UpgradeSummary(request.Target, outcome, report, plan, staged, problem),
                plan?.Output ?? "",
                plan?.Error ?? "",
                plan?.Paths
            );
    }

    // Apply either published every proposed path or threw before reaching this point.
    private static UpgradeFinding Stage(
        string projectFolder,
        IReadOnlyList<UpgradeChange> changes,
        UpgradeReport report,
        HashSet<string> staged,
        CancellationToken token
    )
    {
        const string id = "git.staging";
        using var activity = report.Start(UpgradePhase.Finish, UpgradeOperation.Stage, token, id);
        token.ThrowIfCancellationRequested();
        var finding = GitOperations.StageChanges(projectFolder, changes, path => staged.Add(path), token);
        var step = new UpgradeStep(id, "Staging changes", new MigrationResult([finding]));
        activity.End(step.State, step: step);
        return step.Findings.Single();
    }

    private static AppUpgradeResult Refuse(
        UpgradeTarget target,
        UpgradeReport report,
        UpgradeFinding problem,
        UpgradePlan? plan = null
    ) => AppUpgradeResult.From(new UpgradeSummary(target, UpgradeOutcome.Refused, report, plan, problem: problem));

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
