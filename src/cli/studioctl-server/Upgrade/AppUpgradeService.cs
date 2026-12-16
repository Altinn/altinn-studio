using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using NuGet.Versioning;
using LegacyEngine = Altinn.Studio.Cli.Upgrade.UpgradeEngine;
using LegacyOutcome = Altinn.Studio.Cli.Upgrade.UpgradeOutcome;
using LegacyPlan = Altinn.Studio.Cli.Upgrade.UpgradePlan;
using LegacyProgressState = Altinn.Studio.Cli.Upgrade.UpgradeProgressState;
using LegacyRequest = Altinn.Studio.Cli.Upgrade.UpgradeRequest;
using V2Engine = Altinn.Studio.Cli.UpgradeV2.UpgradeEngine;
using V2Outcome = Altinn.Studio.Cli.UpgradeV2.UpgradeOutcome;
using V2ProgressState = Altinn.Studio.Cli.UpgradeV2.UpgradeProgressState;
using V2Request = Altinn.Studio.Cli.UpgradeV2.UpgradeRequest;
using V2Step = Altinn.Studio.Cli.UpgradeV2.UpgradeStep;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal sealed class AppUpgradeService : IDisposable
{
    private readonly SemaphoreSlim _upgradeLock = new(1, 1);
    private readonly LegacyEngine _legacyEngine = new();
    private readonly V2Engine _engine = new();
    private readonly Func<AppUpgradeRequest, IUpgrade> _createV9Upgrade;

    public AppUpgradeService()
        : this(request => CreateV9Upgrade(request, probeSdk: null)) { }

    internal AppUpgradeService(Func<string, NuGetVersion, CancellationToken, Task<DotnetSdk>> probeSdk)
        : this(request => CreateV9Upgrade(request, probeSdk)) { }

    internal AppUpgradeService(Func<AppUpgradeRequest, IUpgrade> createV9Upgrade) => _createV9Upgrade = createV9Upgrade;

    private static IUpgrade CreateV9Upgrade(
        AppUpgradeRequest request,
        Func<string, NuGetVersion, CancellationToken, Task<DotnetSdk>>? probeSdk
    ) =>
        new V8ToV9Upgrade(
            probeSdk,
            request.ConvertPackageReferences
                ? new V9ProjectMode.UseStudioProjects(request.StudioRoot)
                : new V9ProjectMode.Packages()
        );

    public async Task<AppUpgradeResult> RunAsync(
        AppUpgradeRequest request,
        CancellationToken cancellationToken,
        Action<AppUpgradeProgress>? progress = null
    )
    {
        if (string.IsNullOrWhiteSpace(request.Kind))
            return AppUpgradeResult.Invalid("upgrade kind is required");

        if (string.IsNullOrWhiteSpace(request.ProjectFolder))
            return AppUpgradeResult.Invalid("projectFolder is required");

        if (!UpgradeKinds.IsSupported(request.Kind))
            return AppUpgradeResult.Invalid($"unsupported upgrade kind: {request.Kind}");

        var hostProgress = new HostProgress(progress);
        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return Refuse(
                hostProgress,
                Finding.Failed("checkout.missing", $"projectFolder does not exist: {projectFolder}")
            );

        using var wait = hostProgress.Start("service.wait", "Waiting for upgrade service", cancellationToken);
        await _upgradeLock.WaitAsync(cancellationToken);
        try
        {
            wait.End();
            return await ExecuteAsync(request, projectFolder, hostProgress, cancellationToken);
        }
        finally
        {
            _upgradeLock.Release();
        }
    }

    private async Task<AppUpgradeResult> ExecuteAsync(
        AppUpgradeRequest request,
        string projectFolder,
        HostProgress progress,
        CancellationToken cancellationToken
    )
    {
        LegacyPlan? legacyPlan = null;
        PlannedUpgrade? planned = null;
        V2Step? stagingStep = null;
        var staged = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using (var checkout = progress.Start("checkout.check", "Checking git working tree", cancellationToken))
            {
                if (!request.AllowDirty && !GitOperations.IsWorkingTreeClean(projectFolder, out var gitError))
                {
                    checkout.End(AppUpgradeProgressState.Blocked);
                    return Refuse(
                        progress,
                        gitError is null
                            ? Finding.Failed(
                                "checkout.dirty",
                                "The git repository has local changes. Commit or stash them before upgrading or run with --allow-dirty to ignore the check."
                            )
                            : Finding.Failed(
                                "checkout.statusFailed",
                                $"Could not determine whether the git repository has local changes: {gitError}. Fix the repository before upgrading."
                            )
                    );
                }
                checkout.End(request.AllowDirty ? AppUpgradeProgressState.Skipped : AppUpgradeProgressState.Completed);
            }

            if (request.Kind == UpgradeKinds.V9)
            {
                var plan = await _engine.Plan(
                    new V2Request(projectFolder, _createV9Upgrade(request)),
                    ev => progress.Record(new AppUpgradeProgress(ev.Id, ev.Name, MapProgressState(ev.State), ev.Step)),
                    cancellationToken
                );
                // A plan that changes nothing because steps were blocked has stopped before the app is touched: there
                // is nothing to apply or stage, and the result says so.
                var stopped = plan.Changes.Count == 0 && plan.Steps.Any(step => step.Status == StepStatus.Blocked);
                planned = new PlannedUpgrade(
                    MapOutcome(plan.Outcome),
                    plan.Problem,
                    plan.Steps,
                    [.. plan.Changes.Select(c => new AppFileChange(c.Path.Value, c.Operation, c.ChangedBy))],
                    plan.CanApply && !stopped,
                    token => plan.Apply(token: token),
                    MigrationBlocked: stopped
                );
            }
            else
            {
                var legacyTarget = UpgradeKinds.LegacyTarget(request.Kind);
                var legacyReport = new UpgradeReport(ev =>
                    progress.Record(new AppUpgradeProgress(ev.Id, ev.Name, MapLegacyProgressState(ev.State)))
                );
                legacyPlan = await _legacyEngine.Plan(
                    legacyReport,
                    new LegacyRequest(projectFolder, legacyTarget),
                    cancellationToken
                );
                planned = new PlannedUpgrade(
                    legacyPlan.Outcome,
                    legacyPlan.Problem is { } legacyProblem
                        ? Finding.Failed(
                            legacyProblem.Code,
                            legacyPlan.Paths?.Local(legacyProblem.Message) ?? legacyProblem.Message
                        )
                        : null,
                    [],
                    [.. legacyPlan.Changes.Select(FromLegacyChange)],
                    legacyPlan.CanApply,
                    token => legacyPlan.Apply(cancellationToken: token),
                    legacyPlan.Output,
                    legacyPlan.Error,
                    legacyPlan.MigrationBlocked
                );
            }

            if (planned is { Outcome: LegacyOutcome.Refused, Problem: { } refusal })
                return Refuse(progress, refusal, planned);

            if (!planned.CanApply)
            {
                progress.Omit("workspace.apply", "Applying changes", AppUpgradeProgressState.Skipped);
                progress.Omit("git.staging", "Staging changes", AppUpgradeProgressState.Skipped);
                return Finish(planned.Outcome);
            }

            if (
                !request.AllowDirty
                && GitOperations.CheckNewFiles(projectFolder, planned.Changes, cancellationToken) is { } blocked
            )
            {
                progress.Omit("workspace.apply", "Applying changes", AppUpgradeProgressState.Blocked);
                progress.Omit("git.staging", "Staging changes", AppUpgradeProgressState.Skipped);
                return Finish(LegacyOutcome.Failed, blocked);
            }

            using (var apply = progress.Start("workspace.apply", "Applying changes", cancellationToken))
            {
                planned.Apply(cancellationToken);
                apply.End();
            }

            if (request.AllowDirty)
                progress.Omit("git.staging", "Staging changes", AppUpgradeProgressState.Skipped);
            else
            {
                stagingStep = Stage(projectFolder, planned.Changes, progress, staged, cancellationToken);
                if (stagingStep.Findings.Single() is { Kind: FindingKind.Failed } failure)
                    return Finish(LegacyOutcome.Failed, failure);
            }
            return Finish(planned.Outcome);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Finish(LegacyOutcome.Failed, Finding.Failed("checkout.publicationFailed", ex.Message));
        }
        finally
        {
            legacyPlan?.Dispose();
        }

        AppUpgradeResult Finish(LegacyOutcome outcome, Finding? problem = null) =>
            AppUpgradeResult.From(
                outcome,
                progress.Events,
                planned?.Steps,
                planned?.Changes,
                stagingStep,
                staged,
                problem ?? planned?.Problem,
                planned?.Output ?? "",
                planned?.Error ?? "",
                planned?.MigrationBlocked ?? false
            );
    }

    // Apply either published every proposed path or threw before reaching this point.
    private static V2Step Stage(
        string projectFolder,
        IReadOnlyList<AppFileChange> changes,
        HostProgress progress,
        HashSet<string> staged,
        CancellationToken token
    )
    {
        const string id = "git.staging";
        const string name = "Staging changes";
        using var activity = progress.Start(id, name, token);
        token.ThrowIfCancellationRequested();
        var finding = GitOperations.StageChanges(projectFolder, changes, path => staged.Add(path), token);
        var (status, state) = finding.Kind switch
        {
            FindingKind.Failed => (StepStatus.Failed, AppUpgradeProgressState.Failed),
            FindingKind.Unchanged => (StepStatus.Completed, AppUpgradeProgressState.Skipped),
            _ => (StepStatus.Completed, AppUpgradeProgressState.Completed),
        };
        var step = new V2Step(id, name, status, [finding]);
        activity.End(state, step);
        return step;
    }

    private static AppUpgradeResult Refuse(HostProgress progress, Finding problem, PlannedUpgrade? planned = null) =>
        AppUpgradeResult.From(
            LegacyOutcome.Refused,
            progress.Events,
            planned?.Steps,
            planned?.Changes,
            problem: problem
        );

    private static AppFileChange FromLegacyChange(UpgradeChange change) =>
        new(
            change.Path,
            (change.BeforeHash, change.AfterHash) switch
            {
                (null, _) => FileOperation.Create,
                (_, null) => FileOperation.Delete,
                _ => FileOperation.Replace,
            },
            change.Owners
        );

    private static LegacyOutcome MapOutcome(V2Outcome outcome) =>
        outcome switch
        {
            V2Outcome.Completed => LegacyOutcome.Completed,
            V2Outcome.Manual => LegacyOutcome.Manual,
            V2Outcome.Refused => LegacyOutcome.Refused,
            V2Outcome.Unsupported => LegacyOutcome.Unsupported,
            _ => LegacyOutcome.Failed,
        };

    private static AppUpgradeProgressState MapProgressState(V2ProgressState state) =>
        state switch
        {
            V2ProgressState.Started => AppUpgradeProgressState.Started,
            V2ProgressState.Completed => AppUpgradeProgressState.Completed,
            V2ProgressState.Manual => AppUpgradeProgressState.Manual,
            V2ProgressState.Skipped => AppUpgradeProgressState.Skipped,
            V2ProgressState.Blocked => AppUpgradeProgressState.Blocked,
            _ => AppUpgradeProgressState.Failed,
        };

    private static AppUpgradeProgressState MapLegacyProgressState(LegacyProgressState state) =>
        state switch
        {
            LegacyProgressState.Started => AppUpgradeProgressState.Started,
            LegacyProgressState.Completed => AppUpgradeProgressState.Completed,
            LegacyProgressState.Manual => AppUpgradeProgressState.Manual,
            LegacyProgressState.Skipped => AppUpgradeProgressState.Skipped,
            LegacyProgressState.Blocked => AppUpgradeProgressState.Blocked,
            LegacyProgressState.Cancelled => AppUpgradeProgressState.Cancelled,
            _ => AppUpgradeProgressState.Failed,
        };

    public void Dispose()
    {
        _upgradeLock.Dispose();
    }

    private sealed record PlannedUpgrade(
        LegacyOutcome Outcome,
        Finding? Problem,
        IReadOnlyList<V2Step> Steps,
        IReadOnlyList<AppFileChange> Changes,
        bool CanApply,
        Action<CancellationToken> Apply,
        string Output = "",
        string Error = "",
        bool MigrationBlocked = false
    );

    private sealed class HostProgress(Action<AppUpgradeProgress>? observe)
    {
        private readonly Lock _lock = new();
        private readonly List<AppUpgradeProgress> _events = [];

        public IReadOnlyList<AppUpgradeProgress> Events
        {
            get
            {
                lock (_lock)
                    return [.. _events];
            }
        }

        public Scope Start(string id, string name, CancellationToken token)
        {
            Record(new AppUpgradeProgress(id, name, AppUpgradeProgressState.Started));
            return new Scope(this, id, name, token);
        }

        public void Omit(string id, string name, AppUpgradeProgressState state)
        {
            if (state is not (AppUpgradeProgressState.Skipped or AppUpgradeProgressState.Blocked))
                throw new ArgumentOutOfRangeException(nameof(state));
            Record(new AppUpgradeProgress(id, name, state));
        }

        public void Record(AppUpgradeProgress ev)
        {
            lock (_lock)
            {
                if (ev.State != AppUpgradeProgressState.Started)
                    _events.Add(ev);
                observe?.Invoke(ev);
            }
        }

        public sealed class Scope(HostProgress progress, string id, string name, CancellationToken token) : IDisposable
        {
            private bool _finished;

            public void End(AppUpgradeProgressState state = AppUpgradeProgressState.Completed, V2Step? step = null)
            {
                if (_finished || state == AppUpgradeProgressState.Started)
                    throw new InvalidOperationException("A progress scope must have exactly one terminal state.");
                _finished = true;
                progress.Record(new AppUpgradeProgress(id, name, state, step));
            }

            public void Dispose()
            {
                if (!_finished)
                    End(
                        token.IsCancellationRequested
                            ? AppUpgradeProgressState.Cancelled
                            : AppUpgradeProgressState.Failed
                    );
            }
        }
    }
}

internal static class UpgradeKinds
{
    public const string FrontendV4 = "frontend-v4";
    public const string BackendV8 = "backend-v8";
    public const string V9 = "v9";

    public static bool IsSupported(string kind) => kind is FrontendV4 or BackendV8 or V9;

    public static UpgradeTarget LegacyTarget(string kind) =>
        kind switch
        {
            FrontendV4 => UpgradeTarget.FrontendV4,
            BackendV8 => UpgradeTarget.BackendV8,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a legacy upgrade kind."),
        };
}

internal sealed record AppUpgradeRequest(
    string Kind,
    string ProjectFolder,
    string? StudioRoot,
    bool ConvertPackageReferences,
    bool AllowDirty
);
