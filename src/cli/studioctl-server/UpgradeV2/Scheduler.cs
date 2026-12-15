using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// Runs the migrations of an upgrade. A migration starts when every migration it waits for has ended and every
/// derived value it needs is worked out, on the snapshot as it is then, and its changes are folded into the next
/// snapshot when it ends. What runs beside it cannot touch
/// what it declared, so the result is the one that running the migrations one at a time in their order gives.
/// </summary>
internal sealed class Scheduler(
    MigrationGraph graph,
    AppSnapshot source,
    ToolFolder toolFolder,
    Report report,
    CancellationToken token
)
{
    /// <summary>The stage that opens the files the migrations declared, which other steps name as what blocks them.</summary>
    public const string ReadingId = "app.read";
    private const string ReadingName = "Reading the app";

    private readonly Dictionary<int, UpgradeStep> _ended = [];
    private readonly Dictionary<Task<Ran>, (int Index, ValueList<string> BlockedBy)> _running = [];
    private readonly List<IDerived> _needed = [.. graph.Migrations.SelectMany(m => m.Needs).Distinct()];
    private readonly Dictionary<Task<Worked>, IDerived> _working = [];
    private readonly DerivedValues _derived = new();
    private readonly HashSet<IDerived> _notDerived = [];
    private readonly Dictionary<AppPath, List<string>> _changedBy = [];
    private readonly AppSnapshot _source = source;
    private AppSnapshot _current = source;

    public async Task<Schedule> Run()
    {
        var unreadable = Read();
        foreach (var derived in _needed)
            Derive(derived);
        var waiting = Enumerable.Range(0, graph.Migrations.Count).ToList();
        try
        {
            while (waiting.Count > 0 || _running.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var ready = waiting
                    .Where(i =>
                        graph.WaitsFor(i).All(wait => _ended.ContainsKey(wait.Migration))
                        && graph.Migrations[i].Needs.All(derived => !_working.ContainsValue(derived))
                    )
                    .ToList();
                foreach (var index in ready)
                {
                    waiting.Remove(index);
                    Start(index, unreadable);
                }

                // A migration that is blocked ends without running, and may be all that another one waited for. So
                // wait for something that runs only when nothing more can start.
                if (ready.Count > 0)
                    continue;
                var ended = await Task.WhenAny(_running.Keys.Concat<Task>(_working.Keys));
                if (ended is Task<Ran> ran)
                    Fold(ran);
                else if (ended is Task<Worked> worked)
                    Derived(worked);
            }
        }
        finally
        {
            try
            {
                await Task.WhenAll(_running.Keys.Concat<Task>(_working.Keys));
            }
            catch (OperationCanceledException)
            {
                // A migration never outlives the upgrade that started it, and the cancellation is already on its way.
            }
        }

        return new Schedule(
            _current,
            _changedBy.ToDictionary(file => file.Key, file => (ValueList<string>)[.. file.Value])
        );
    }

    private void Start(int index, HashSet<AppFileContent> unreadable)
    {
        var migration = graph.Migrations[index];
        report.Started(migration.Id, migration.Name);
        var (blockedBy, canRun) = Blockers(index, unreadable);
        if (!canRun)
        {
            End(index, Step(migration, StepStatus.Blocked, [], blockedBy: blockedBy));
            return;
        }

        var app = _current;
        _running.Add(Task.Run(() => Execute(migration, app), token), (index, blockedBy));
    }

    // Ends a migration that ran, and makes its changes part of the app when they are kept.
    private void Fold(Task<Ran> task)
    {
        var (index, blockedBy) = _running[task];
        _running.Remove(task);
        var ran = task.GetAwaiter().GetResult();
        var step = Outcome(graph.Migrations[index], ran, blockedBy);
        if (step.Status is StepStatus.Completed or StepStatus.Manual)
        {
            foreach (var write in ran.Writes)
            {
                // Nothing that ran beside it may have changed a file it edits, or put one where it creates one.
                if (!ReferenceEquals(_current.Find(write.Path)?.Content, write.Before))
                    throw new InvalidOperationException($"{write.Path} changed while '{step.Id}' was editing it.");
                _current = write.After is null ? _current.Without(write.Path) : _current.With(write.Path, write.After);
                if (!_changedBy.TryGetValue(write.Path, out var migrations))
                {
                    migrations = [];
                    _changedBy.Add(write.Path, migrations);
                }
                migrations.Add(step.Id);
            }
        }
        End(index, step);
    }

    private void End(int index, UpgradeStep step)
    {
        _ended.Add(index, step);
        report.Ended(1 + _needed.Count + index, step);
    }

    // Starts working out a derived value, unless the app before the upgrade has it at hand.
    private void Derive(IDerived derived)
    {
        report.Started(derived.Id, derived.Name);
        if (_source.TryGiven(derived, out var given))
        {
            _derived.Set(derived, given);
            report.Ended(derived.Id, derived.Name, UpgradeProgressState.Completed);
            return;
        }

        _working.Add(Task.Run(() => Work(derived), token), derived);
    }

    private async Task<Worked> Work(IDerived derived)
    {
        var run = new DerivedRun(token);
        try
        {
            var value = await derived.Work(run, _source, toolFolder);
            token.ThrowIfCancellationRequested();
            return new Worked(value, run.Findings, null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new Worked(null, run.Findings, error);
        }
    }

    // Ends the working out of a derived value. It is a step when it has something to say.
    private void Derived(Task<Worked> task)
    {
        var derived = _working[task];
        _working.Remove(task);
        var worked = task.GetAwaiter().GetResult();
        List<Finding> findings = [.. worked.Findings];
        if (worked.Error is not null)
            findings.Add(Finding.Failed("derived.failed", worked.Error.Message));

        var failed = findings.Any(f => f.Kind == FindingKind.Failed);
        if (failed)
            _notDerived.Add(derived);
        else
            _derived.Set(derived, worked.Value);

        if (findings.Count == 0)
        {
            report.Ended(derived.Id, derived.Name, UpgradeProgressState.Completed);
            return;
        }

        var status = (failed, findings.Any(f => f.Kind == FindingKind.Manual)) switch
        {
            (true, _) => StepStatus.Failed,
            (_, true) => StepStatus.Manual,
            _ => StepStatus.Completed,
        };
        report.Ended(1 + _needed.IndexOf(derived), new UpgradeStep(derived.Id, derived.Name, status, [.. findings]));
    }

    /// <summary>
    /// Runs every migration whose changes were kept once more, on the result, and gives the files each would change.
    /// A migration that changes its own result, or that another migration undid, shows up here.
    /// </summary>
    public async Task<ValueList<(string MigrationId, ValueList<AppPath> Files)>> ChangesOnSecondRun(AppSnapshot result)
    {
        var steps = report.Steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        var runs = graph
            .Migrations.Where(m => steps[m.Id].Status is StepStatus.Completed or StepStatus.Manual)
            .Select(m => (m.Id, Run: Task.Run(() => Execute(m, result), token)))
            .ToList();
        var changed = new List<(string, ValueList<AppPath>)>();
        foreach (var (id, run) in runs)
        {
            var ran = await run;
            if (ran.Error is not null)
                throw new InvalidOperationException($"Migration '{id}' failed when run on its own result.", ran.Error);
            if (ran.Writes.Count > 0)
                changed.Add((id, [.. ran.Writes.Select(write => write.Path)]));
        }
        return [.. changed];
    }

    // Opens every declared file of the app before the upgrade, and says once which ones cannot be read. Gives their
    // contents, so that a migration that declared one is blocked by this stage.
    private HashSet<AppFileContent> Read()
    {
        report.Started(ReadingId, ReadingName);
        var declared = graph
            .Migrations.SelectMany(m => m.Reads.Concat(m.SourceReads).Concat(m.Edits))
            .Distinct()
            .SelectMany(kind => _source.Find(kind.Pattern).Select(found => (File: kind, Found: found)))
            .OrderBy(file => file.Found.Path)
            .ToList();
        Parallel.ForEach(
            declared,
            new ParallelOptions { CancellationToken = token },
            file => file.Found.Content.Open(file.File)
        );

        var findings = new List<Finding>();
        var unreadable = new HashSet<AppFileContent>();
        foreach (var (file, found) in declared)
        {
            var problems = Problems(found.Path, found.Content.Open(file));
            if (problems.Count > 0 && unreadable.Add(found.Content))
                findings.AddRange(problems);
        }

        if (findings.Count == 0)
            report.Ended(ReadingId, ReadingName, UpgradeProgressState.Completed);
        else
            report.Ended(0, new UpgradeStep(ReadingId, ReadingName, StepStatus.Manual, [.. findings]));
        return unreadable;
    }

    private static ValueList<Finding> Problems(AppPath path, object opened) =>
        opened switch
        {
            AppFileError error => [Finding.Unreadable(path, error)],
            IAppDocument document => [.. document.Problems.Select(problem => Finding.Unreadable(path, problem))],
            _ => [],
        };

    // What keeps a migration's changes from being kept, and whether it can run at all. It cannot when a file it
    // declared cannot be read, or when a migration it shares a file with did not have its changes kept: the app is
    // then not as the migration expects it. Blocked only by what it requires, it runs to say what it finds.
    private (ValueList<string> BlockedBy, bool CanRun) Blockers(int index, HashSet<AppFileContent> unreadable)
    {
        var migration = graph.Migrations[index];
        var blockedBy = new List<string>();
        var canRun = true;
        foreach (var wait in graph.WaitsFor(index))
        {
            var earlier = _ended[wait.Migration];
            var kept = earlier.Status is StepStatus.Completed or StepStatus.Manual;
            if (earlier.Status == StepStatus.Blocked)
                blockedBy.AddRange(earlier.BlockedBy);
            else if (!kept || (wait.Required && earlier.Status != StepStatus.Completed))
                blockedBy.Add(earlier.Id);
            if (wait.SharedFiles is not null && !kept)
                canRun = false;
        }

        foreach (var derived in migration.Needs.Where(_notDerived.Contains))
        {
            blockedBy.Add(derived.Id);
            canRun = false;
        }

        var files = migration
            .Reads.Concat(migration.Edits)
            .SelectMany(kind => _current.Find(kind.Pattern).Select(found => (kind, found)))
            .Concat(
                migration.SourceReads.SelectMany(kind => _source.Find(kind.Pattern).Select(found => (kind, found)))
            );
        foreach (var (kind, there) in files)
        {
            if (Problems(there.Path, there.Content.Open(kind)).Count == 0)
                continue;
            if (!unreadable.Contains(there.Content))
                throw new InvalidOperationException(
                    $"{there.Path} cannot be read after an earlier migration changed it."
                );
            blockedBy.Add(ReadingId);
            canRun = false;
        }

        return ([.. blockedBy.Distinct(StringComparer.Ordinal)], canRun);
    }

    private Ran Execute(MigrationDefinition migration, AppSnapshot app)
    {
        var run = new MigrationRun(migration, app, _source, _derived, token);
        try
        {
            migration.Run(run);
            token.ThrowIfCancellationRequested();
            return new Ran(run.Findings, run.Writes(), null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new Ran(run.Findings, [], error);
        }
    }

    private UpgradeStep Outcome(MigrationDefinition migration, Ran ran, ValueList<string> blockedBy)
    {
        if (blockedBy.Count > 0)
        {
            // What it found stands. What it says it changed does not, and neither does a failure on an app that is
            // not as it expects.
            List<Finding> found =
            [
                .. ran.Findings.Where(f => f.Kind is not (FindingKind.Changed or FindingKind.Failed)),
            ];
            if (ran.Writes.Count > 0)
            {
                var names = graph.Migrations.Where(m => blockedBy.Contains(m.Id)).Select(m => $"'{m.Name}'");
                found.Add(
                    Finding.Unchanged(
                        "migration.notApplied",
                        $"Did not change {string.Join(", ", ran.Writes.Select(write => write.Path))}, because {string.Join(", ", names)} did not complete. Resolve that and run the upgrade again.",
                        [.. ran.Writes.Select(write => new Evidence(write.Path))]
                    )
                );
            }
            return Step(migration, StepStatus.Blocked, [.. found], blockedBy: blockedBy);
        }

        if (ran.Error is not null)
            return Step(
                migration,
                StepStatus.Failed,
                [.. ran.Findings, Finding.Failed("migration.failed", ran.Error.Message)]
            );
        if (ran.Findings.Any(f => f.Kind == FindingKind.Failed))
            return Step(migration, StepStatus.Failed, [.. ran.Findings]);

        var status = ran.Findings.Any(f => f.Kind == FindingKind.Manual) ? StepStatus.Manual : StepStatus.Completed;
        return Step(migration, status, [.. ran.Findings], [.. ran.Writes.Select(write => write.Path)]);
    }

    private static UpgradeStep Step(
        MigrationDefinition migration,
        StepStatus status,
        ValueList<Finding> findings,
        ValueList<AppPath> changed = default,
        ValueList<string> blockedBy = default
    ) => new(migration.Id, migration.Name, status, findings, changed, blockedBy, migration.Migration.CleanMessage);

    private sealed record Ran(IReadOnlyList<Finding> Findings, ValueList<FileWrite> Writes, Exception? Error);

    private sealed record Worked(object? Value, IReadOnlyList<Finding> Findings, Exception? Error);
}

/// <summary>What running the migrations gave: the app after them, and which migrations changed each file, in order.</summary>
internal sealed record Schedule(AppSnapshot Result, IReadOnlyDictionary<AppPath, ValueList<string>> ChangedBy);
