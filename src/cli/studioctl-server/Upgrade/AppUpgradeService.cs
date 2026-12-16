using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using NuGet.Versioning;
using GitOperations = Altinn.Studio.Cli.Upgrade.GitOperations;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal sealed class AppUpgradeService : IDisposable
{
    private readonly SemaphoreSlim _upgradeLock = new(1, 1);
    private readonly UpgradeEngine _engine = new();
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
        UpgradePlan? plan = null;
        AppFileChange[] changes = [];
        var stopped = false;
        UpgradeStep? stagingStep = null;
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

            var upgrade = request.Kind switch
            {
                UpgradeKinds.FrontendV4 => new Frontend3To4Upgrade(),
                UpgradeKinds.BackendV8 => new V7ToV8Upgrade(),
                UpgradeKinds.V9 => _createV9Upgrade(request),
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            };
            plan = await _engine.Plan(
                new UpgradeRequest(projectFolder, upgrade),
                ev => progress.Record(new AppUpgradeProgress(ev.Id, ev.Name, MapProgressState(ev.State), ev.Step)),
                cancellationToken
            );
            changes = [.. plan.Changes.Select(c => new AppFileChange(c.Path.Value, c.Operation, c.ChangedBy))];
            if (plan.Outcome == UpgradeOutcome.Refused)
                return Finish(plan.Outcome);

            stopped = changes.Length == 0 && plan.Steps.Any(step => step.Status == StepStatus.Blocked);
            if (!plan.CanApply || stopped)
            {
                progress.Omit("workspace.apply", "Applying changes", AppUpgradeProgressState.Skipped);
                progress.Omit("git.staging", "Staging changes", AppUpgradeProgressState.Skipped);
                return Finish(plan.Outcome);
            }

            if (
                !request.AllowDirty
                && GitOperations.CheckNewFiles(projectFolder, changes, cancellationToken) is { } blocked
            )
            {
                progress.Omit("workspace.apply", "Applying changes", AppUpgradeProgressState.Blocked);
                progress.Omit("git.staging", "Staging changes", AppUpgradeProgressState.Skipped);
                return Finish(UpgradeOutcome.Failed, blocked);
            }

            using (var apply = progress.Start("workspace.apply", "Applying changes", cancellationToken))
            {
                plan.Apply(token: cancellationToken);
                apply.End();
            }

            if (request.AllowDirty)
                progress.Omit("git.staging", "Staging changes", AppUpgradeProgressState.Skipped);
            else
            {
                stagingStep = Stage(projectFolder, changes, progress, staged, cancellationToken);
                if (stagingStep.Findings.Single() is { Kind: FindingKind.Failed } failure)
                    return Finish(UpgradeOutcome.Failed, failure);
            }
            return Finish(plan.Outcome);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Finish(UpgradeOutcome.Failed, Finding.Failed("checkout.publicationFailed", ex.Message));
        }

        AppUpgradeResult Finish(UpgradeOutcome outcome, Finding? problem = null) =>
            AppUpgradeResult.From(
                outcome,
                progress.Events,
                plan?.Steps,
                changes,
                stagingStep,
                staged,
                problem ?? plan?.Problem,
                stopped
            );
    }

    // Apply either published every proposed path or threw before reaching this point.
    private static UpgradeStep Stage(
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
        var step = new UpgradeStep(id, name, status, [finding]);
        activity.End(state, step);
        return step;
    }

    private static AppUpgradeResult Refuse(HostProgress progress, Finding problem) =>
        AppUpgradeResult.From(UpgradeOutcome.Refused, progress.Events, problem: problem);

    private static AppUpgradeProgressState MapProgressState(UpgradeProgressState state) =>
        state switch
        {
            UpgradeProgressState.Started => AppUpgradeProgressState.Started,
            UpgradeProgressState.Completed => AppUpgradeProgressState.Completed,
            UpgradeProgressState.Manual => AppUpgradeProgressState.Manual,
            UpgradeProgressState.Skipped => AppUpgradeProgressState.Skipped,
            UpgradeProgressState.Blocked => AppUpgradeProgressState.Blocked,
            _ => AppUpgradeProgressState.Failed,
        };

    public void Dispose()
    {
        _upgradeLock.Dispose();
    }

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

            public void End(AppUpgradeProgressState state = AppUpgradeProgressState.Completed, UpgradeStep? step = null)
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
}

internal sealed record AppUpgradeRequest(
    string Kind,
    string ProjectFolder,
    string? StudioRoot,
    bool ConvertPackageReferences,
    bool AllowDirty
);
