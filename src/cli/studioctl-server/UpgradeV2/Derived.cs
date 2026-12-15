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
internal sealed class Derived<T>(string id, string name, Func<DerivedRun, Task<T?>> work) : IDerived
    where T : class
{
    public string Id => id;
    public string Name => name;

    async Task<object?> IDerived.Work(DerivedRun run) => await work(run);
}

/// <summary>A derived value, whatever it is a value of.</summary>
internal interface IDerived
{
    /// <summary>Names the step in reports, and to the migrations it blocks when it fails.</summary>
    string Id { get; }

    /// <summary>What a person sees the step as, such as <c>Loading the project</c>.</summary>
    string Name { get; }

    Task<object?> Work(DerivedRun run);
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
