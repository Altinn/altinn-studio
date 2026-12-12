namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Accumulates a result for transformations which discover messages as they work.</summary>
internal sealed class MigrationLog
{
    private readonly List<UpgradeMessage> _messages = [];
    private readonly List<UpgradeFinding> _findings = [];

    public MigrationResult Result => new(_messages, _findings);

    public void Message(UpgradeMessageStatus status, string text) => _messages.Add(new(text, status));

    public void Info(string text) => Message(UpgradeMessageStatus.Info, text);

    public void Skip(string text) => Message(UpgradeMessageStatus.Skip, text);

    public void Ok(string text) => Message(UpgradeMessageStatus.Ok, text);

    public void Todo(string text) => Message(UpgradeMessageStatus.Todo, text);

    public void Warning(string text) => Message(UpgradeMessageStatus.Warning, text);

    public void Failed(string text) => Message(UpgradeMessageStatus.Failed, text);

    public void Add(UpgradeFinding finding) => _findings.Add(finding);

    public void AddRange(IEnumerable<UpgradeFinding> findings) => _findings.AddRange(findings);

    public void DescribeStep(IReadOnlyList<UpgradeFinding> findings) => AddRange(findings);
}
