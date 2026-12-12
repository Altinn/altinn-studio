using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> PolicyMessages(UpgradeFinding finding)
    {
        // The installed command prints the reason on the warning line, followed by the action.
        if (finding.Detail is OwnerGrantMissing missing)
        {
            yield return new UpgradeMessage(GrantFailure(missing.Grant, missing.Failure), UpgradeMessageStatus.Warning);
            yield return new UpgradeMessage(
                "Grant is still missing and must be added by hand. See warning above.",
                Status(finding)
            );
            yield break;
        }
        var text = (finding.Code, finding.Detail) switch
        {
            ("policy.missingOwnerPolicy", _) =>
                "Could not find config/authorization/policy.xml; skipped service-owner policy migration.",
            ("policy.ownerEncoding", _) =>
                $"{Path.GetFileName(AppPaths.Policy)} is not valid UTF-8 (it may use a legacy encoding such as "
                    + "ISO-8859-1); skipped service-owner policy migration. Convert the file to UTF-8 and re-run "
                    + "the upgrade.",
            ("policy.ownerRoot", _) =>
                "policy.xml does not contain a <Policy> root element; skipped service-owner policy migration.",
            ("policy.ownerXml", ProcessReadFailure error) =>
                $"Could not parse {Path.GetFileName(AppPaths.Policy)} ({ProcessDiagnostic(error)}); skipped service-owner policy "
                    + "migration. Please verify the org has read/write/complete rights manually.",
            ("policy.verifyOwnerGrant", OwnerGrantReview { Required: var grant }) =>
                "policy.xml contains one or more Deny rules, which this migration cannot evaluate "
                    + "statically; the analysis of the app owner's rights is inconclusive and no rule was "
                    + $"inserted. Please verify manually that the app owner '{grant.Org}' is permitted (and "
                    + $"not denied) the action(s) [{string.Join(", ", grant.Actions)}] on "
                    + $"{grant.Org}/{grant.App}, as the v9 workflow engine requires.",
            ("policy.checkEndEvents", _) =>
                "Could not read config/process/process.bpmn, so end-event-scoped grants in policy.xml "
                    + "could not be verified against the process and were not counted when checking the "
                    + "app owner's rights.",
            ("policy.addedOwnerGrant", OwnerGrantAdded { Grant: var grant }) =>
                $"Added a policy rule granting the app owner '{grant.Org}' the action(s) "
                    + $"[{string.Join(", ", grant.Actions)}] on {grant.Org}/{grant.App} in any process state. "
                    + "The v9 workflow engine reads and writes the instance as the service owner while it moves "
                    + "the process on, so these rights are required for the process to advance. Please review "
                    + "the new rule.",
            ("policy.missingUserPolicy", _) =>
                "Could not find config/authorization/policy.xml; skipped extending user rules.",
            ("policy.unreadableUserPolicy", _) =>
                $"Could not read {Path.GetFileName(AppPaths.Policy)} as UTF-8 XML; skipped extending user rules to "
                    + "the inserted service tasks.",
            ("policy.extendUserRules", TaskGrantReview review) =>
                $"{RuleObstacle(review.Obstacle)} Left policy.xml unchanged. Give "
                    + "users who can read or write in a task the same actions on the service tasks inserted "
                    + "after it: "
                    + string.Join(
                        "; ",
                        review.Scopes.Select(scope =>
                            $"{scope.Anchor} -> {string.Join(", ", scope.Targets.Select(task => task.Id))}"
                        )
                    )
                    + ".",
            ("policy.addedTaskGrants", TaskGrantsAdded grants) =>
                "Gave users read/write on the service tasks the upgrade inserted, where policy.xml grants them "
                    + $"only per task: {string.Join("; ", grants.Rules.Select(AddedTaskGrant))}. Please review the new rules.",
            _ => throw new InvalidDataException($"Unknown policy finding {finding.Code}."),
        };
        yield return new UpgradeMessage(text, Status(finding));
    }

    private static string AddedTaskGrant(TaskGrantAdded grant) =>
        $"added rule {grant.RuleId} giving the subjects of rule {grant.Source.Label} {string.Join(", ", grant.Actions)} on "
        + string.Join(", ", grant.Targets.Select(task => task.Id));

    private static string RuleObstacle(TaskGrantObstacle obstacle) =>
        obstacle switch
        {
            TaskGrantObstacle.Rule { Issue: PolicyRuleIssue.Deny or PolicyRuleIssue.UnsupportedEffect } =>
                "policy.xml contains Deny rules, which this step cannot evaluate.",
            TaskGrantObstacle.Rule { Issue: PolicyRuleIssue.Condition } =>
                "policy.xml contains a rule with a Condition, which this step cannot evaluate.",
            TaskGrantObstacle.Rule { Issue: PolicyRuleIssue.UnsupportedTarget } target =>
                $"Rule {target.Source.Label} has a Target this step cannot evaluate.",
            TaskGrantObstacle.Rule { Issue: PolicyRuleIssue.InvalidTaskResource } scope =>
                $"Rule {scope.Source.Label} scopes a task outside an org and app resource.",
            TaskGrantObstacle.Insertion => "Could not add the rules to policy.xml safely.",
            _ => throw new ArgumentOutOfRangeException(nameof(obstacle)),
        };

    private static string GrantFailure(OwnerGrant grant, PolicyEdit.Refused failure) =>
        failure.Reason switch
        {
            PolicyEditFailure.NoInsertionPoint =>
                "Could not find an insertion point in policy.xml. Please grant the app owner the action(s) "
                    + $"[{string.Join(", ", grant.Actions)}] manually.",
            PolicyEditFailure.InvalidXml =>
                $"Inserting the service-owner rule into {Path.GetFileName(AppPaths.Policy)} would produce invalid XML "
                    + $"({failure.Diagnostic}). Left the file unchanged - please grant the app owner the action(s) "
                    + $"[{string.Join(", ", grant.Actions)}] manually.",
            PolicyEditFailure.MissingInsertedRule =>
                $"Could not insert the service-owner rule into {Path.GetFileName(AppPaths.Policy)} safely (the "
                    + "insertion point appears to be inside a comment or other non-element content). Left the "
                    + $"file unchanged - please grant the app owner the action(s) [{string.Join(", ", grant.Actions)}] "
                    + "manually.",
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };
}
