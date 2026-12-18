using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>One upgrade of an app, such as from v8 to v9 of the app library.</summary>
internal interface IUpgrade
{
    /// <summary>Refuses the upgrade before any migration runs, or returns <c>null</c>.</summary>
    Task<Finding?> Preflight(string appFolder, CancellationToken token);

    /// <summary>
    /// Says why the upgrade does not take the app as it was read, such as an app on another version than the one the
    /// upgrade starts from, or returns <c>null</c>. No migration runs on an app the upgrade does not take.
    /// </summary>
    Finding? Unsupported(AppDescription source);

    /// <summary>
    /// The migrations, in order. The result of the upgrade is what running them one at a time in this order gives.
    /// </summary>
    IReadOnlyList<IMigration> Migrations();

    /// <summary>
    /// Checks the settled result. A failure rejects the plan, a manual finding keeps its edits.
    /// </summary>
    Task<Verification> Verify(AppDescription before, AppSnapshot after, VerificationRun run);
}

internal sealed record Verification(Finding? Problem, ValueList<FileWrite> LockFiles = default);

internal sealed class VerificationRun(Derivations values, ToolFolder tools, CancellationToken token) : ToolRun(token)
{
    public ToolFolder Tools => tools;

    public T? Get<T>(Derived<T> value)
        where T : class => values.Get(value);

    public T? TryGet<T>(Derived<T> value)
        where T : class => values.TryGet(value);
}

/// <summary>The app to upgrade, the upgrade and the snapshot used to select it, if any.</summary>
internal sealed record UpgradeRequest(string AppFolder, IUpgrade Upgrade, AppSnapshot? Source = null);

/// <summary>
/// Plans an upgrade without touching the app. The plan says what was found and what would change, and only applying
/// the plan writes to the app's folder.
/// </summary>
internal sealed class UpgradeEngine
{
    private const string VerifyingId = "upgrade.verify";
    private const string VerifyingName = "Verifying the upgrade";

    public async Task<UpgradePlan> Plan(
        UpgradeRequest request,
        Action<UpgradeProgress>? progress = null,
        CancellationToken token = default
    )
    {
        using var toolFolder = new ToolFolder(request.AppFolder);
        var report = new Report(progress);
        AppDescription? before = request.Source?.Description;
        UpgradePlan Stopped(UpgradeOutcome outcome, Finding? problem) =>
            new(outcome, problem, report.Steps) { Source = before };

        try
        {
            if (await request.Upgrade.Preflight(request.AppFolder, token) is { } refusal)
                return Stopped(UpgradeOutcome.Refused, refusal);

            var checkout = new Checkout(request.AppFolder);
            var source = request.Source ?? checkout.Read(token);
            before = source.Description;
            if (request.Upgrade.Unsupported(before) is { } unsupported)
                return Stopped(UpgradeOutcome.Unsupported, unsupported);

            var graph = MigrationGraph.Build(request.Upgrade.Migrations());
            var scheduler = new Scheduler(graph, source, toolFolder, report, token);
            var schedule = await scheduler.Run();
            if (report.Steps.Any(step => step.Status == StepStatus.Failed))
                return Stopped(UpgradeOutcome.Failed, null);

            report.ReportBlockedMigrations();
            report.Started(VerifyingId, VerifyingName);
            var run = new VerificationRun(scheduler.Values, toolFolder, token);
            var verification = await NotStable(scheduler, graph, schedule.Result) is { } unstable
                ? new Verification(unstable)
                : await request.Upgrade.Verify(before, schedule.Result, run);
            var problem = verification.Problem;
            if (problem is { Kind: not FindingKind.Manual })
            {
                report.Ended(VerifyingId, VerifyingName, UpgradeProgressState.Failed);
                return Stopped(UpgradeOutcome.Failed, toolFolder.InApp(problem));
            }
            if (problem is not null)
                run.Report(problem);
            if (run.Findings.Count == 0)
                report.Ended(VerifyingId, VerifyingName, UpgradeProgressState.Completed);
            else
            {
                var status = run.Findings.Any(finding => finding.Kind == FindingKind.Manual)
                    ? StepStatus.Manual
                    : StepStatus.Completed;
                report.Ended(
                    Report.Stage.Verification,
                    new UpgradeStep(VerifyingId, VerifyingName, status, [.. run.Findings.Select(toolFolder.InApp)])
                );
            }

            var changes = Changes(source, schedule);
            if (verification.LockFiles.Count > 0)
            {
                const string id = "project.lockFiles";
                const string name = "Package lock files";
                report.Started(id, name);
                var findings = new List<Finding>();
                foreach (var write in verification.LockFiles)
                {
                    changes.Add((new FileChange(write.Path, FileOperation.Replace, [id]), write));
                    findings.Add(
                        Finding.Changed("project.lockUpdated", $"Updated {write.Path}.", [new Evidence(write.Path)])
                    );
                }
                report.Ended(
                    Report.Stage.Verification,
                    new UpgradeStep(
                        id,
                        name,
                        StepStatus.Completed,
                        [.. findings],
                        [.. verification.LockFiles.Select(write => write.Path)]
                    ),
                    index: 1
                );
            }

            var complete = report.Steps.All(step => step.Status == StepStatus.Completed);
            return new UpgradePlan(
                complete ? UpgradeOutcome.Completed : UpgradeOutcome.Manual,
                null,
                report.Steps,
                checkout,
                [.. changes.OrderBy(item => item.Change.Path)]
            )
            {
                Source = before,
                Target = schedule.Result.Description,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Stopped(
                UpgradeOutcome.Failed,
                toolFolder.InApp(Finding.Failed("upgrade.interrupted", error.Message))
            );
        }
    }

    private static async Task<Finding?> NotStable(Scheduler scheduler, MigrationGraph graph, AppSnapshot result)
    {
        var again = await scheduler.ChangesOnSecondRun(result);
        if (again.Count == 0)
            return null;

        var names = graph.Migrations.ToDictionary(m => m.Id, m => m.Name, StringComparer.Ordinal);
        var evidence = again.SelectMany(m => m.Evidence.Concat(m.Files.Select(file => new Evidence(file)))).Distinct();
        var prefix = again.All(m => m.Failure is null) ? "run again on its own result, " : "";
        var what = again.Select(m =>
            m.Failure is not null
                ? $"'{names[m.MigrationId]}' failed when run on its own result: {m.Failure}"
                : $"'{names[m.MigrationId]}' changes {string.Join(", ", m.Files)}"
        );
        return Finding.Failed(
            "upgrade.notStable",
            $"The upgrade did not settle: {prefix}{string.Join("; ", what)}. No changes were applied.",
            [.. evidence]
        );
    }

    // The files that are not as they were, each with the migrations that changed it.
    private static List<(FileChange Change, FileWrite Write)> Changes(AppSnapshot source, Schedule schedule)
    {
        var changes = new List<(FileChange, FileWrite)>();
        foreach (var (path, changedBy) in schedule.ChangedBy)
        {
            var before = source.Find(path)?.Content;
            var after = schedule.Result.Find(path)?.Content;
            if (before?.Hash == after?.Hash)
                continue;

            var operation = (before, after) switch
            {
                (null, _) => FileOperation.Create,
                (_, null) => FileOperation.Delete,
                _ => FileOperation.Replace,
            };
            changes.Add((new FileChange(path, operation, changedBy), new FileWrite(path, before, after)));
        }
        return changes;
    }
}
