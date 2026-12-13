namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Local to one rule. Captures findings and proposed filesystem edits in discovery order.</summary>
internal sealed class MigrationResultBuilder
{
    public List<UpgradeFinding> Findings { get; } = [];
    public List<WorkspaceEdit> Edits { get; } = [];

    public MigrationResult Build() => new(Findings, Edits);
}
