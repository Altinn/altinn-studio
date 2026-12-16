using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Says which rules of the authorization policy cannot be read. Altinn authorization reads no rule of a policy that has
/// one, so the app cannot authorize anything. The migrations that go through the rules leave out one they cannot parse
/// without a word, because this check is where a person is told.
/// </summary>
internal sealed class PolicyRules : IMigration
{
    public string Id => "app.policyRules";
    public string Name => "Policy rules";
    public string CleanMessage => "Every rule of the policy can be read";

    public void Define(MigrationBuilder migration)
    {
        var policy = migration.ReadsSource(FormsAppFiles.Policy);
        migration.Runs(run =>
        {
            if (run.Read(policy) is not { } file)
                return;

            var parser = new FormsPolicyParser(file.Document);
            foreach (var rule in file.Document.Rules)
            {
                if (!parser.TryParse(rule, out _, out var problem))
                    run.Report(Finding.Unreadable(file.Path, problem));
            }
        });
    }

    internal static List<(PolicyRuleEntry Entry, PolicyRule Rule)> Parsed(FormsPolicyDocument document)
    {
        var parser = new FormsPolicyParser(document);
        var rules = new List<(PolicyRuleEntry Entry, PolicyRule Rule)>();
        foreach (var entry in document.Rules)
        {
            if (parser.TryParse(entry, out var rule, out _))
                rules.Add((entry, rule));
        }

        return rules;
    }
}
