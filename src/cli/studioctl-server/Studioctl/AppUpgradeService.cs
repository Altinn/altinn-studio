using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal sealed class AppUpgradeService : IDisposable
{
    internal const string MinimumV9SdkVersion = UpgradeEngine.MinimumV9SdkVersion;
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

        var run = new UpgradeRun(target, progress);
        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return run.Refuse(UpgradeFinding.Failed("checkout.missing", new CheckoutLocation(projectFolder)));

        using var wait = run.Trace.Start(UpgradePhase.Inspect, UpgradeOperation.WaitForService, cancellationToken);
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
            using var checkout = run.Trace.Start(
                UpgradePhase.Inspect,
                UpgradeOperation.CheckCheckout,
                cancellationToken
            );
            if (!allowDirty && !GitOperations.IsWorkingTreeClean(projectFolder, out var gitError))
            {
                checkout.End(UpgradeActivityState.Blocked);
                return run.Refuse(
                    gitError is null
                        ? UpgradeFinding.Failed("checkout.dirty")
                        : UpgradeFinding.Failed("checkout.statusFailed", new GitDiagnostic(gitError))
                );
            }
            checkout.End(allowDirty ? UpgradeActivityState.Skipped : UpgradeActivityState.Completed);
            using var plan = await _engine.Plan(run.Trace, request, cancellationToken);
            if (plan.Assessment is { Outcome: UpgradeOutcome.Refused, Problem: { } problem })
            {
                run.Record(plan);
                return run.Refuse(problem);
            }

            // Applying consumes the plan. Keep the decision for staging and the final receipt.
            var publish = plan.CanApply;
            UpgradeFinding? blocked = null;
            try
            {
                if (publish && !allowDirty)
                {
                    phase = "staging";
                    blocked = GitOperations.CheckNewFiles(projectFolder, plan.Assessment.Changes, cancellationToken);
                }
                if (publish && blocked is null)
                {
                    phase = "apply";
                    using var apply = run.Trace.Start(UpgradePhase.Apply, UpgradeOperation.Apply, cancellationToken);
                    // This host publishes immediately. Leave unrelated concurrent edits alone.
                    plan.Apply(UpgradeValidation.Destinations, cancellationToken: cancellationToken);
                    apply.End();
                }
                else
                    run.Trace.Omit(
                        UpgradePhase.Apply,
                        UpgradeOperation.Apply,
                        blocked is null ? UpgradeActivityState.NotRun : UpgradeActivityState.Blocked
                    );
            }
            finally
            {
                run.Record(plan);
            }

            if (blocked is not null)
            {
                run.Trace.Omit(UpgradePhase.Finish, UpgradeOperation.Stage, UpgradeActivityState.NotRun);
                return run.Finish(
                    UpgradeOutcome.Failed,
                    blocked,
                    new UpgradeCheck("staging", UpgradeCheckStatus.Blocked) { Code = blocked.Code }
                );
            }

            if (publish && !allowDirty)
            {
                phase = "staging";
                var staging = run.Stage(projectFolder, cancellationToken);
                if (staging.IsFailure)
                    return run.Finish(
                        UpgradeOutcome.Failed,
                        staging,
                        new UpgradeCheck(phase, UpgradeCheckStatus.Failed)
                    );
            }
            else
                run.Trace.Omit(
                    UpgradePhase.Finish,
                    UpgradeOperation.Stage,
                    publish ? UpgradeActivityState.Skipped : UpgradeActivityState.NotRun
                );
            return run.Finish(plan.Assessment.Outcome);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return run.Finish(
                UpgradeOutcome.Failed,
                UpgradeFinding.Failed("checkout.publicationFailed", new GitDiagnostic(ex.Message)),
                new UpgradeCheck(phase, UpgradeCheckStatus.Failed)
            );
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
    internal CheckoutPaths? Paths { get; init; }
    public UpgradeSummary? Summary { get; init; }

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message, "", "", []);
}
