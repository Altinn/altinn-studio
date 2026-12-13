using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;

internal enum PolicyEditFailure
{
    NoInsertionPoint,
    InvalidXml,
    MissingInsertedRule,
    UnverifiedGrants,
}

internal sealed record PolicyRuleLayout(string Prefix, string Newline, ValueList<string> RuleIds);

internal abstract record PolicyEdit
{
    internal sealed record Proposed(string Text, XElement Root, ValueList<string> RuleIds) : PolicyEdit;

    internal sealed record Refused(PolicyEditFailure Reason, int Line = 0, string? Diagnostic = null) : PolicyEdit;
}

/// <summary>
/// Both policy migrations insert complete rules into the original document. They share its
/// namespace, rule numbering and formatting, and must verify real elements after insertion.
/// </summary>
internal static partial class PolicyRuleInsertion
{
    internal static PolicyEdit Propose(string source, XElement root, int count, Func<PolicyRuleLayout, string> rulesXml)
    {
        var prefix = root.GetPrefixOfNamespace(root.Name.Namespace);
        var p = string.IsNullOrEmpty(prefix) ? "" : prefix + ":";
        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = source.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var index = lines.FindIndex(line =>
        {
            var text = line.TrimStart();
            return text.StartsWith($"<{p}ObligationExpressions", StringComparison.Ordinal)
                || text.StartsWith($"</{p}Policy", StringComparison.Ordinal);
        });
        if (index < 0)
            return new PolicyEdit.Refused(PolicyEditFailure.NoInsertionPoint);

        var (idPrefix, first) = NextRuleId(root);
        ValueList<string> ids = [.. Enumerable.Range(0, count).Select(offset => $"{idPrefix}:{first + offset}")];
        lines.Insert(index, rulesXml(new PolicyRuleLayout(p, newline, ids)));
        var result = string.Join(newline, lines);

        XElement? updatedRoot;
        try
        {
            updatedRoot = XDocument.Parse(result).Root;
        }
        catch (XmlException error)
        {
            return new PolicyEdit.Refused(PolicyEditFailure.InvalidXml, index + 1, error.Message);
        }

        // A parse alone can accept rule text inside a comment or CDATA. Require a direct child
        // for each ID. The task rule migration also checks the resulting grants.
        var present = updatedRoot
            ?.Elements()
            .Where(element => element.Name.LocalName == "Rule")
            .Select(element => element.Attribute("RuleId")?.Value)
            .ToHashSet(StringComparer.Ordinal);
        if (updatedRoot is null || present is null || !ids.All(present.Contains))
            return new PolicyEdit.Refused(PolicyEditFailure.MissingInsertedRule, index + 1);
        return new PolicyEdit.Proposed(result, updatedRoot, ids);
    }

    private static (string Prefix, int Next) NextRuleId(XElement root)
    {
        var max = 0;
        var prefix = "urn:altinn:example:ruleid";
        foreach (var rule in root.Elements().Where(element => element.Name.LocalName == "Rule"))
        {
            var match = RuleIdPattern().Match(rule.Attribute("RuleId")?.Value ?? "");
            if (match.Success && int.TryParse(match.Groups["num"].Value, out var number) && number > max)
            {
                max = number;
                prefix = match.Groups["prefix"].Value;
            }
        }
        return (prefix, max + 1);
    }

    [GeneratedRegex(@"^(?<prefix>.*ruleid):(?<num>\d+)$")]
    private static partial Regex RuleIdPattern();
}
