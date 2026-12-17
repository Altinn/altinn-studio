using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.Frontend3To4;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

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
        Action<UpgradeProgress>? progress = null
    )
    {
        if (string.IsNullOrWhiteSpace(request.ProjectFolder))
            return AppUpgradeResult.Invalid("projectFolder is required");

        if (request.Kind is not null && !UpgradeKinds.IsSupported(request.Kind))
            return AppUpgradeResult.Invalid($"unsupported upgrade kind: {request.Kind}");

        var hostProgress = new HostProgress(progress);
        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return Refuse(
                request,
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
        var applied = new HashSet<AppPath>();
        UpgradeStep? stagingStep = null;
        try
        {
            using (var checkout = progress.Start("checkout.check", "Checking git working tree", cancellationToken))
            {
                if (!request.AllowDirty && !GitOperations.IsWorkingTreeClean(projectFolder, out var gitError))
                {
                    checkout.End(UpgradeProgressState.Blocked);
                    return Refuse(
                        request,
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
                checkout.End(request.AllowDirty ? UpgradeProgressState.Skipped : UpgradeProgressState.Completed);
            }

            AppSnapshot? source = null;
            if (request.Kind is null)
            {
                source = new Checkout(projectFolder).Read(cancellationToken);
                var kind = UpgradeKinds.Infer(source.Description);
                if (
                    kind is null
                    && request.ConvertPackageReferences
                    && StudioProjects.ReferencesApi(source.Description, request.StudioRoot, projectFolder)
                )
                    kind = UpgradeKinds.V9;
                if (kind is null)
                    return Finish(
                        UpgradeOutcome.Unsupported,
                        Finding.Failed(
                            "project.unknownUpgrade",
                            "Could not determine the upgrade from the app files. Specify frontend-v4, backend-v8 or v9."
                        )
                    );
                request = request with { Kind = kind };
            }

            var upgrade = request.Kind switch
            {
                UpgradeKinds.FrontendV4 => new Frontend3To4Upgrade(),
                UpgradeKinds.BackendV8 => new V7ToV8Upgrade(),
                UpgradeKinds.V9 => _createV9Upgrade(request),
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            };
            plan = await _engine.Plan(
                new UpgradeRequest(projectFolder, upgrade, source),
                progress.Record,
                cancellationToken
            );
            if (plan.Outcome == UpgradeOutcome.Refused)
                return Finish(plan.Outcome);

            if (!plan.CanApply || (plan.Changes.Count == 0 && plan.HasBlockedMigrations))
            {
                progress.Omit("workspace.apply", "Applying changes", UpgradeProgressState.Skipped);
                progress.Omit("git.staging", "Staging changes", UpgradeProgressState.Skipped);
                return Finish(plan.Outcome);
            }

            if (
                !request.AllowDirty
                && GitOperations.CheckNewFiles(projectFolder, plan.Changes, cancellationToken) is { } blocked
            )
            {
                progress.Omit("workspace.apply", "Applying changes", UpgradeProgressState.Blocked);
                progress.Omit("git.staging", "Staging changes", UpgradeProgressState.Skipped);
                return Finish(UpgradeOutcome.Failed, blocked);
            }

            if (request.DryRun)
            {
                progress.Omit("workspace.apply", "Applying changes", UpgradeProgressState.Skipped);
                progress.Omit("git.staging", "Staging changes", UpgradeProgressState.Skipped);
                return Finish(plan.Outcome);
            }

            using (var apply = progress.Start("workspace.apply", "Applying changes", cancellationToken))
            {
                plan.Apply(path => applied.Add(path), cancellationToken);
                apply.End();
            }

            if (request.AllowDirty)
                progress.Omit("git.staging", "Staging changes", UpgradeProgressState.Skipped);
            else
            {
                stagingStep = Stage(projectFolder, plan.Changes, progress, cancellationToken);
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
            AppUpgradeResult.From(request, outcome, plan, stagingStep, problem ?? plan?.Problem, applied);
    }

    // Apply either published every proposed path or threw before reaching this point.
    private static UpgradeStep Stage(
        string projectFolder,
        IReadOnlyList<FileChange> changes,
        HostProgress progress,
        CancellationToken token
    )
    {
        const string id = "git.staging";
        const string name = "Staging changes";
        using var activity = progress.Start(id, name, token);
        token.ThrowIfCancellationRequested();
        var finding = GitOperations.StageChanges(projectFolder, changes, token);
        var (status, state) = finding.Kind switch
        {
            FindingKind.Failed => (StepStatus.Failed, UpgradeProgressState.Failed),
            FindingKind.Unchanged => (StepStatus.Completed, UpgradeProgressState.Skipped),
            _ => (StepStatus.Completed, UpgradeProgressState.Completed),
        };
        var step = new UpgradeStep(id, name, status, [finding]);
        activity.End(state, step);
        return step;
    }

    private static AppUpgradeResult Refuse(AppUpgradeRequest request, Finding problem) =>
        AppUpgradeResult.From(request, UpgradeOutcome.Refused, problem: problem);

    public void Dispose()
    {
        _upgradeLock.Dispose();
    }

    private sealed class HostProgress(Action<UpgradeProgress>? observe)
    {
        private readonly Lock _lock = new();

        public Scope Start(string id, string name, CancellationToken token)
        {
            Record(new UpgradeProgress(id, name, UpgradeProgressState.Started));
            return new Scope(this, id, name, token);
        }

        public void Omit(string id, string name, UpgradeProgressState state)
        {
            if (state is not (UpgradeProgressState.Skipped or UpgradeProgressState.Blocked))
                throw new ArgumentOutOfRangeException(nameof(state));
            Record(new UpgradeProgress(id, name, state));
        }

        public void Record(UpgradeProgress ev)
        {
            lock (_lock)
                observe?.Invoke(ev);
        }

        public sealed class Scope(HostProgress progress, string id, string name, CancellationToken token) : IDisposable
        {
            private bool _finished;

            public void End(UpgradeProgressState state = UpgradeProgressState.Completed, UpgradeStep? step = null)
            {
                if (_finished || state == UpgradeProgressState.Started)
                    throw new InvalidOperationException("A progress scope must have exactly one terminal state.");
                _finished = true;
                progress.Record(new UpgradeProgress(id, name, state, step));
            }

            public void Dispose()
            {
                if (!_finished)
                    End(token.IsCancellationRequested ? UpgradeProgressState.Cancelled : UpgradeProgressState.Failed);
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

    public static string? Infer(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.LibraryV8OrEarlier legacy when legacy.Library?.TargetsMajor(7) == true => BackendV8,
            AppDescription.FormsApp.LibraryV8OrEarlier { FrontendVersion.Major: 3 } => FrontendV4,
            AppDescription.FormsApp.LibraryV8OrEarlier legacy when legacy.Library?.TargetsMajor(8) == true => V9,
            // The v9 upgrade can resume after moving the packages, even if it kept a customized index page.
            AppDescription.FormsApp.LibraryV9OrLater current when current.Library.TargetsMajor(9) => V9,
            AppDescription.FormsApp.Inconsistent resumed when resumed.Library.TargetsMajor(9) => V9,
            _ => null,
        };
}

internal sealed record AppUpgradeRequest(
    string? Kind,
    string ProjectFolder,
    string? StudioRoot,
    bool ConvertPackageReferences,
    bool AllowDirty,
    bool IncludeReport = false,
    bool DryRun = false
);
