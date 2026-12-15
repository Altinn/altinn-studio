using System.Collections.Immutable;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>A stable input revision. Returned edits apply at the end of the rule; tool rules may flush early.</summary>
internal sealed record MigrationContext(
    UpgradeApp App,
    CancellationToken CancellationToken,
    Action<IReadOnlyList<WorkspaceEdit>>? ApplyIntermediate = null,
    Action<AppPath, byte[]?, byte[]>? RecordExternal = null
)
{
    internal string Root => App.Root;

    /// <summary>
    /// Flushes intermediate edits to the private workspace so an external tool (such as <c>dotnet restore</c>)
    /// can observe them before the rule finishes. Enabled only for rules with <see cref="Migration.AllowsIntermediateWrites"/>.
    /// </summary>
    internal void Flush(IReadOnlyList<WorkspaceEdit> edits)
    {
        if (ApplyIntermediate is null)
            throw new InvalidOperationException("Intermediate writes are not enabled for this migration.");
        ApplyIntermediate(edits);
    }

    /// <summary>
    /// Records an edit already written on disk inside the private workspace by an external SDK tool
    /// (such as <c>dotnet restore</c> updating <c>packages.lock.json</c>).
    /// </summary>
    internal void RecordExternalWrite(AppPath path, byte[]? before, byte[] after)
    {
        if (RecordExternal is null)
            throw new InvalidOperationException("Intermediate writes are not enabled for this migration.");
        RecordExternal(path, before, after);
    }
}

/// <summary>A blocked rule may inspect inputs and return findings, with no edits.</summary>
internal delegate Task<IReadOnlyList<UpgradeFinding>> InspectSource(
    UpgradeApp app,
    CancellationToken cancellationToken
);

/// <summary>One migration rule or read-only source check in an upgrade pipeline.</summary>
internal sealed record Migration(string Id, string Name, Func<MigrationContext, Task<MigrationResult>> Execute)
{
    public string CleanMessage { get; init; } = "No changes";
    public bool OmitWhenEmpty { get; init; }
    public bool ReadOnly { get; init; }
    public bool AllowsIntermediateWrites { get; init; }

    /// <summary>A recovery action that also applies when the rule cannot return its own findings.</summary>
    public UpgradeFinding? FailureAction { get; init; }

    /// <summary>Manual work here must withhold the entire proposal, including independent changes.</summary>
    public bool RequiredForApplication { get; init; }

    /// <summary>All of these rules must have completed before this rule can propose changes.</summary>
    public ImmutableArray<string> Prerequisites { get; private init; } = [];

    /// <summary>Optional source check that can report findings even when the edit is blocked.</summary>
    public InspectSource? AnalyzeIfBlocked { get; init; }

    /// <summary>Adding a condition to a group preserves each member's own prerequisites.</summary>
    public Migration Requires(Migration? prerequisite) =>
        prerequisite is null || Prerequisites.Contains(prerequisite.Id)
            ? this
            : this with
            {
                Prerequisites = Prerequisites.Add(prerequisite.Id),
            };

    public static Migration Define(
        string id,
        string name,
        Func<MigrationContext, MigrationResult> execute,
        string cleanMessage = "No changes"
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(id, name, context => Task.FromResult(execute(context))) { CleanMessage = cleanMessage };
    }

    public static Migration Define(
        string id,
        string name,
        Func<MigrationContext, Task<MigrationResult>> execute,
        string cleanMessage = "No changes"
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(id, name, execute) { CleanMessage = cleanMessage };
    }

    /// <summary>A read-only source check that must not propose filesystem edits.</summary>
    public static Migration Check(
        string id,
        string name,
        Func<UpgradeApp, MigrationResult> inspect,
        string cleanMessage = "No changes"
    ) => Check(id, name, app => Task.FromResult(inspect(app)), cleanMessage);

    public static Migration Check(
        string id,
        string name,
        Func<UpgradeApp, Task<MigrationResult>> inspect,
        string cleanMessage = "No changes"
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(id, name, context => inspect(context.App)) { CleanMessage = cleanMessage, ReadOnly = true };
    }
}
