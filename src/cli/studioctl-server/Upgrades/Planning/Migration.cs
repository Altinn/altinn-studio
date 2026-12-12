using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Input to one migration. A rule returns its edits directly or proposes them through the edit collector.
/// </summary>
internal sealed record MigrationContext(AppFiles Files, CandidateWriter Edits, CancellationToken CancellationToken)
{
    internal string Root => Files.Root;
}

/// <summary>A blocked rule may inspect inputs and return findings, with no edit batch or writer.</summary>
internal delegate Task<IReadOnlyList<UpgradeFinding>> InspectSource(
    AppFiles files,
    CancellationToken cancellationToken
);

/// <summary>Which revisions the rule needs to see while it runs.</summary>
internal enum MigrationKind
{
    Transform,
    SourceCheck,
    Tool,
}

/// <summary>One independently executable rule. Its identity is independent of display text.</summary>
internal sealed record Migration
{
    private Migration(string id, Func<MigrationContext, Task<MigrationResult>> execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Execute = execute;
    }

    public string Id { get; }
    public Func<MigrationContext, Task<MigrationResult>> Execute { get; }
    internal MigrationKind Kind { get; private init; }

    /// <summary>A recovery action that also applies when the rule cannot return its own findings.</summary>
    public UpgradeFinding? FailureAction { get; init; }

    /// <summary>A read-only check which needs no restored target.</summary>
    public static Migration CheckSource(string id, Func<AppFiles, MigrationResult> inspect) =>
        CheckSource(id, files => Task.FromResult(inspect(files)));

    public static Migration CheckSource(string id, Func<AppFiles, Task<MigrationResult>> inspect) =>
        new(id, context => inspect(context.Files)) { Kind = MigrationKind.SourceCheck };

    /// <summary>MSBuild and NuGet must observe each intermediate revision in the private tree.</summary>
    internal static Migration RunTool(string id, Func<MigrationContext, Task<MigrationResult>> execute) =>
        new(id, execute) { Kind = MigrationKind.Tool };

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

    public static Migration Define(string id, Func<MigrationContext, MigrationResult> execute) =>
        new(id, context => Task.FromResult(execute(context)));

    public static Migration Define(string id, Func<MigrationContext, Task<MigrationResult>> execute) =>
        new(id, execute);
}
