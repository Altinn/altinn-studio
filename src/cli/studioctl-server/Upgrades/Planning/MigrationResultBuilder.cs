namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Local to one rule. A result captures the decisions and proposals in discovery order.</summary>
internal sealed class MigrationResultBuilder
{
    public List<UpgradeFinding> Findings { get; } = [];
    public List<DocumentEdit> Edits { get; } = [];
    public List<DirectoryRetirement> Retirements { get; } = [];

    public MigrationResult Build() => new(Findings, Edits, Retirements);
}
