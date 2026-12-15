using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;

/// <summary>Applies the known scenarios to the app's C# source.</summary>
internal sealed class KnownScenarioMigration(CSharpSourceScanner scanner)
{
    /// <summary>Every known scenario, in run order. One line per scenario.</summary>
    public static readonly IReadOnlyList<IKnownScenario> All =
    [
        new UnlockWriteRelockInProcessDataReadScenario(),
        new UserIdFromHttpContextInCallbackCodeScenario(),
    ];

    /// <summary>
    /// Applies every scenario in order, preserving each scenario's own ordering of source sites.
    /// </summary>
    public MigrationResult Migrate() =>
        new(findings: [.. All.SelectMany(scenario => scenario.Apply(scanner).Findings)]);
}
