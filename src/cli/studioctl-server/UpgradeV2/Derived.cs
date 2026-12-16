using System.Collections.Concurrent;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// A value the engine works out from the app before the upgrade, once, for everything that needs it: such as the
/// app's project, which takes a restore to load. Working it out is a step of the upgrade, with a name and findings.
/// It can turn out to have no value, which is not a failure: what needs it then does without. When working it out
/// fails, what needs it is blocked.
/// </summary>
internal sealed class Derived<T> : IDerived
    where T : class
{
    private readonly Func<DerivedRun, AppFolder, Task<T?>>? _tools;
    private readonly Func<DerivedRun, Task<T?>>? _work;

    public Derived(string id, string name, Func<DerivedRun, Task<T?>> work)
    {
        Id = id;
        Name = name;
        _work = work;
    }

    internal Derived(string id, string name, Func<DerivedRun, AppFolder, Task<T?>> tools)
    {
        Id = id;
        Name = name;
        _tools = tools;
    }

    public string Id { get; }
    public string Name { get; }

    async Task<object?> IDerived.Work(DerivedRun run, AppSnapshot app, ToolFolder toolFolder) =>
        (_work, _tools) switch
        {
            ({ } work, _) => await work(run),
            (_, { } tools) => await toolFolder.Use(app, folder => tools(run, folder), run.Token),
            _ => throw new InvalidOperationException($"'{Id}' has nothing that works it out."),
        };
}

/// <summary>Makes derived values that tools work out. Tools run one at a time, in a private folder.</summary>
internal static class Derived
{
    /// <summary>A value worked out in a folder that has the app before the upgrade as files.</summary>
    /// <param name="id">Names the step.</param>
    /// <param name="name">What a person sees the step as.</param>
    /// <param name="work">Works the value out. The folder has every file of the app.</param>
    public static Derived<T> ByTools<T>(string id, string name, Func<DerivedRun, AppFolder, Task<T?>> work)
        where T : class => new(id, name, work);
}

/// <summary>A derived value, whatever it is a value of.</summary>
internal interface IDerived
{
    /// <summary>Names the step in reports, and to the migrations it blocks when it fails.</summary>
    string Id { get; }

    /// <summary>What a person sees the step as, such as <c>Loading the project</c>.</summary>
    string Name { get; }

    Task<object?> Work(DerivedRun run, AppSnapshot app, ToolFolder toolFolder);
}

/// <summary>Reaches a derived value a migration declared to need.</summary>
internal sealed class Needed<T>
    where T : class
{
    internal Needed(MigrationBuilder by, Derived<T> derived) => (By, Derived) = (by, derived);

    internal MigrationBuilder By { get; }
    internal Derived<T> Derived { get; }
}

/// <summary>One working out of a derived value, and what it reports.</summary>
internal sealed class DerivedRun
{
    private readonly List<Finding> _findings = [];

    internal DerivedRun(CancellationToken token) => Token = token;

    public CancellationToken Token { get; }

    internal IReadOnlyList<Finding> Findings => _findings;

    public void Report(Finding finding) => _findings.Add(finding);
}

/// <summary>
/// Works out the derived values of one upgrade, each once, however many migrations need it at the same time.
/// </summary>
internal sealed class Derivations(
    AppSnapshot source,
    List<IDerived> needed,
    ToolFolder toolFolder,
    Report report,
    CancellationToken token
)
{
    private readonly ConcurrentDictionary<IDerived, Lazy<Task<Worked>>> _worked = new();

    /// <summary>
    /// Works a value out, or waits for the working out that is under way. Gives whether there is a value to get,
    /// which there is not when working it out failed.
    /// </summary>
    public async Task<bool> Ensure(IDerived derived)
    {
        var worked = _worked.GetOrAdd(
            derived,
            value => new Lazy<Task<Worked>>(() => Task.Run(() => Work(value), token))
        );
        return !(await worked.Value).Failed;
    }

    /// <summary>The value, or <c>null</c> when it turned out to have none.</summary>
    public T? Get<T>(Derived<T> derived)
        where T : class =>
        _worked.TryGetValue(derived, out var worked) && worked.Value.IsCompletedSuccessfully
            ? worked.Value.Result.Value as T
            : throw new InvalidOperationException($"'{derived.Id}' is not worked out.");

    /// <summary>Waits for every working out that was started, so that none outlives the upgrade.</summary>
    public async Task Settled()
    {
        try
        {
            await Task.WhenAll(_worked.Values.Select(worked => worked.Value));
        }
        catch (OperationCanceledException)
        {
            // The cancellation is already on its way to whoever asked.
        }
    }

    private async Task<Worked> Work(IDerived derived)
    {
        report.Started(derived.Id, derived.Name);
        var place = 1 + needed.IndexOf(derived);
        if (source.TryGiven(derived, out var given))
        {
            report.EndedWithNothingToSay(place, derived.Id, derived.Name);
            return new Worked(given, Failed: false);
        }

        var run = new DerivedRun(token);
        object? value = null;
        List<Finding> findings;
        try
        {
            value = await derived.Work(run, source, toolFolder);
            token.ThrowIfCancellationRequested();
            findings = [.. run.Findings];
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            findings = [.. run.Findings, Finding.Failed("derived.failed", error.Message)];
        }

        var failed = findings.Any(f => f.Kind == FindingKind.Failed);
        if (findings.Count == 0)
            report.EndedWithNothingToSay(place, derived.Id, derived.Name);
        else
        {
            var status = (failed, findings.Any(f => f.Kind == FindingKind.Manual)) switch
            {
                (true, _) => StepStatus.Failed,
                (_, true) => StepStatus.Manual,
                _ => StepStatus.Completed,
            };
            report.Ended(place, new UpgradeStep(derived.Id, derived.Name, status, [.. findings]));
        }
        return new Worked(failed ? null : value, failed);
    }

    private sealed record Worked(object? Value, bool Failed);
}
