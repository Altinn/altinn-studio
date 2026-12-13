using System.Collections.Immutable;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>A stable input revision. Only the returned proposal can change it.</summary>
internal sealed record MigrationContext(UpgradeApp App, CancellationToken CancellationToken)
{
    internal string Root => App.Root;
    internal AppFiles Files => App.Files;
    internal AppDescription Description => App.Description;
}

/// <summary>A blocked rule may inspect inputs and return findings, with no edit batch or writer.</summary>
internal delegate Task<IReadOnlyList<UpgradeFinding>> InspectSource(
    AppFiles files,
    CancellationToken cancellationToken
);

/// <summary>Each kind of rule receives only the operations it needs.</summary>
internal abstract record Migration
{
    private Migration(string id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Id = id;
        Name = name;
    }

    public string Id { get; }
    public string Name { get; }
    public string CleanMessage { get; init; } = "No changes";
    public bool OmitWhenEmpty { get; init; }

    internal sealed record Rule(string Id, string Name, Func<MigrationContext, Task<MigrationResult>> Plan)
        : Migration(Id, Name);

    internal sealed record SourceCheck(string Id, string Name, Func<AppFiles, Task<MigrationResult>> Inspect)
        : Migration(Id, Name);

    internal sealed record Tool(
        string Id,
        string Name,
        Func<MigrationContext, CandidateWriter, Task<MigrationResult>> Run
    ) : Migration(Id, Name);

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

    public static Rule Define(
        string id,
        string name,
        Func<MigrationContext, MigrationResult> execute,
        string cleanMessage = "No changes"
    ) => new(id, name, context => Task.FromResult(execute(context))) { CleanMessage = cleanMessage };

    public static Rule Define(
        string id,
        string name,
        Func<MigrationContext, Task<MigrationResult>> execute,
        string cleanMessage = "No changes"
    ) => new(id, name, execute) { CleanMessage = cleanMessage };

    /// <summary>A read-only check which needs no restored target.</summary>
    public static Migration CheckSource(
        string id,
        string name,
        Func<AppFiles, MigrationResult> inspect,
        string cleanMessage = "No changes"
    ) => CheckSource(id, name, files => Task.FromResult(inspect(files)), cleanMessage);

    public static Migration CheckSource(
        string id,
        string name,
        Func<AppFiles, Task<MigrationResult>> inspect,
        string cleanMessage = "No changes"
    ) => new SourceCheck(id, name, inspect) { CleanMessage = cleanMessage };

    /// <summary>MSBuild and NuGet must observe each intermediate revision in the private tree.</summary>
    internal static Migration RunTool(
        string id,
        string name,
        Func<MigrationContext, CandidateWriter, Task<MigrationResult>> execute,
        string cleanMessage = "No changes"
    ) => new Tool(id, name, execute) { CleanMessage = cleanMessage };
}
