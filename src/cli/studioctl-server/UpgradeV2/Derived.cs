using System.Collections.Concurrent;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// A value the engine works out from the app for everything that needs it: such as the app's project, which takes a
/// restore to load. Working it out is a step of the upgrade, with a name and findings.
/// <list type="bullet">
/// <item>
/// A value worked out from the app before the upgrade is worked out once, when the upgrade starts.
/// </item>
/// <item>
/// A value worked out from kinds of file that migrations edit is worked out for the app as the migration that needs
/// it sees it, and again only when those files have changed. A migration that needs it reads those files.
/// </item>
/// </list>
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

    internal Derived(string id, string name, ValueList<AppFileKind> from, Func<DerivedRun, AppFolder, Task<T?>> tools)
    {
        Id = id;
        Name = name;
        From = from;
        _tools = tools;
    }

    public string Id { get; }
    public string Name { get; }
    public ValueList<AppFileKind> From { get; } = [];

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
    public static Derived<T> ByTools<T>(string id, string name, Func<DerivedRun, AppFolder, Task<T?>> work)
        where T : class => new(id, name, [], work);

    /// <summary>
    /// A value worked out in a folder that has the app as files, as the migration that needs the value sees it.
    /// </summary>
    /// <param name="id">Names the step.</param>
    /// <param name="name">What a person sees the step as.</param>
    /// <param name="from">
    /// The kinds of file the value depends on. It is worked out again when one of those files has changed, and not
    /// when any other file has.
    /// </param>
    /// <param name="work">Works the value out. The folder has every file of the app.</param>
    public static Derived<T> ByTools<T>(
        string id,
        string name,
        ValueList<AppFileKind> from,
        Func<DerivedRun, AppFolder, Task<T?>> work
    )
        where T : class =>
        from.Count > 0 ? new(id, name, from, work) : throw new ArgumentException("No kind of file.", nameof(from));
}

/// <summary>A derived value, whatever it is a value of.</summary>
internal interface IDerived
{
    /// <summary>Names the step in reports, and to the migrations it blocks when it fails.</summary>
    string Id { get; }

    /// <summary>What a person sees the step as, such as <c>Loading the project</c>.</summary>
    string Name { get; }

    /// <summary>
    /// The kinds of file the value is worked out from, as migrations leave them. None for a value worked out from
    /// the app before the upgrade.
    /// </summary>
    ValueList<AppFileKind> From { get; }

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
/// Works out the derived values of one upgrade, each once for the files it is worked out from, however many
/// migrations need it at the same time.
/// </summary>
internal sealed class Derivations(
    AppSnapshot source,
    List<IDerived> needed,
    ToolFolder toolFolder,
    Report report,
    CancellationToken token
)
{
    private readonly ConcurrentDictionary<(IDerived Derived, string Files), Lazy<Task<Worked>>> _worked = new();

    /// <summary>
    /// Works a value out for an app, or waits for the working out that is under way. Gives whether there is a value
    /// to get, which there is not when working it out failed.
    /// </summary>
    /// <param name="derived">The value.</param>
    /// <param name="app">The app as the migration that needs the value sees it.</param>
    /// <param name="tell">Whether the working out is a step of the upgrade that the host hears of.</param>
    public async Task<bool> Ensure(IDerived derived, AppSnapshot app, bool tell = true)
    {
        var from = From(derived, app);
        var worked = _worked.GetOrAdd(
            (derived, Files(derived, from)),
            _ => new Lazy<Task<Worked>>(() => Task.Run(() => Work(derived, from, tell), token))
        );
        return !(await worked.Value).Failed;
    }

    /// <summary>The value for an app, or <c>null</c> when it turned out to have none.</summary>
    public T? Get<T>(Derived<T> derived, AppSnapshot app)
        where T : class =>
        _worked.TryGetValue((derived, Files(derived, From(derived, app))), out var worked)
        && worked.Value.IsCompletedSuccessfully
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

    // The app a value is worked out from: the one before the upgrade, unless it depends on files migrations edit.
    private AppSnapshot From(IDerived derived, AppSnapshot app) => derived.From.Count == 0 ? source : app;

    // Names the files a value is worked out from, by where they are and what is in them.
    private static string Files(IDerived derived, AppSnapshot app) =>
        string.Join(
            "\n",
            derived
                .From.SelectMany(kind => app.Find(kind.Pattern))
                .Select(file => $"{file.Path}:{file.Content.Hash}")
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
        );

    private async Task<Worked> Work(IDerived derived, AppSnapshot app, bool tell)
    {
        if (tell)
            report.Started(derived.Id, derived.Name);
        var place = 1 + needed.IndexOf(derived);
        if (source.TryGiven(derived, out var given))
        {
            if (tell)
                report.EndedWithNothingToSay(place, derived.Id, derived.Name);
            return new Worked(given, Failed: false);
        }

        var run = new DerivedRun(token);
        object? value = null;
        List<Finding> findings;
        try
        {
            value = await derived.Work(run, app, toolFolder);
            token.ThrowIfCancellationRequested();
            findings = [.. run.Findings];
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            findings = [.. run.Findings, Finding.Failed("derived.failed", error.Message)];
        }

        var failed = findings.Any(f => f.Kind == FindingKind.Failed);
        if (tell && findings.Count == 0)
            report.EndedWithNothingToSay(place, derived.Id, derived.Name);
        else if (tell)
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
