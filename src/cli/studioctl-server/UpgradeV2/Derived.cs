using System.Collections.Concurrent;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// A value the engine works out from the app before the upgrade, once, for everything that needs it: such as the
/// app's project, which takes a restore to load. Working it out is a step of the upgrade, with a name and findings.
/// <para>
/// It can turn out to have no value, which is not a failure: what needs it then does without. When working it out
/// fails, what needs it is blocked.
/// </para>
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

    async Task<object?> IDerived.Work(DerivedRun run, AppSnapshot source, ToolFolder toolFolder) =>
        (_work, _tools) switch
        {
            ({ } work, _) => await work(run),
            (_, { } tools) => await toolFolder.Use(source, folder => tools(run, folder), run.Token),
            _ => throw new InvalidOperationException($"'{Id}' has nothing that works it out."),
        };
}

/// <summary>Makes derived values.</summary>
internal static class Derived
{
    /// <summary>
    /// A value that tools work out, in a private folder that has the app before the upgrade as files. Tools run one
    /// at a time there.
    /// </summary>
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

    Task<object?> Work(DerivedRun run, AppSnapshot source, ToolFolder toolFolder);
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

/// <summary>The derived values of one upgrade, as far as they have been worked out.</summary>
internal sealed class DerivedValues
{
    private readonly ConcurrentDictionary<IDerived, object?> _values = new();

    /// <summary>The value, or <c>null</c> when it turned out to have none.</summary>
    public T? Get<T>(Derived<T> derived)
        where T : class =>
        _values.TryGetValue(derived, out var value)
            ? value as T
            : throw new InvalidOperationException($"'{derived.Id}' is not worked out yet.");

    internal void Set(IDerived derived, object? value) => _values[derived] = value;
}
