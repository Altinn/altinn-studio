using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;

internal static class PolicyEvidence
{
    internal static UpgradeEvidence File(int line = 0, string symbol = "") =>
        UpgradeEvidence.File(AppPaths.Policy, line, symbol);
}

internal sealed record PolicyRule(string? Id, int Number, int Line)
{
    // A missing RuleId is addressed by position, both in inserted XML and in the local CLI.
    internal string Label => Id ?? $"#{Number}";

    internal static PolicyRule From(XElement rule, int index) =>
        new(rule.Attribute("RuleId")?.Value, index + 1, ((IXmlLineInfo)rule).LineNumber);

    internal UpgradeEvidence Evidence => PolicyEvidence.File(Line, "Rule");
}

internal sealed record OwnerGrant(string Org, string App, ValueList<string> Actions);

internal sealed record OwnerGrantReview(OwnerGrant Required, ValueList<PolicyRule> DeniedBy) : UpgradeDetail;

internal sealed record OwnerGrantAdded(OwnerGrant Grant, string RuleId) : UpgradeDetail;

internal sealed record OwnerGrantMissing(OwnerGrant Grant, PolicyEdit.Refused Failure) : UpgradeDetail;

internal sealed record EndEventCheck(ValueList<string> EndEventIds, ProcessReadFailure? Error) : UpgradeDetail;

internal sealed record PolicyServiceTask(string Id, string Type)
{
    internal UpgradeEvidence Evidence => ProcessEvidence.Task(Id, Type);
}

internal sealed record TaskGrantScope(string Anchor, ValueList<PolicyServiceTask> Targets);

internal enum PolicyRuleIssue
{
    Deny,
    UnsupportedEffect,
    Condition,
    UnsupportedTarget,
    InvalidTaskResource,
}

internal abstract record TaskGrantObstacle(UpgradeEvidence Evidence)
{
    internal sealed record Rule(PolicyRule Source, PolicyRuleIssue Issue) : TaskGrantObstacle(Source.Evidence);

    internal sealed record Insertion(PolicyEdit.Refused Failure)
        : TaskGrantObstacle(PolicyEvidence.File(Failure.Line, "Rule"));
}

internal sealed record TaskGrantReview(ValueList<TaskGrantScope> Scopes, TaskGrantObstacle Obstacle) : UpgradeDetail;

internal sealed record TaskGrantAdded(
    PolicyRule Source,
    string RuleId,
    ValueList<string> Actions,
    ValueList<PolicyServiceTask> Targets
);

internal sealed record TaskGrantsAdded(ValueList<TaskGrantAdded> Rules) : UpgradeDetail;
