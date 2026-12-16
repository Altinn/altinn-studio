using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Gives the service owner the rights a v9 app uses as the service owner, when the policy does not give them. v8 moved
/// the process on with the token of the user. v9 reads and writes the instance as the service owner while it moves the
/// process on, and deletes the instance as the service owner when the app deletes it at process end. The service owner
/// also gets <c>complete</c>, at an end event, so that the policy gives it what the policy of a new v9 app does.
/// </summary>
/// <remarks>
/// Only a rule that holds in every task counts, since the app needs these rights in whichever task the instance is in.
/// A rule with a condition does not count, and a policy with a rule that denies is left to a person, since either can
/// take away what a rule that permits gives.
/// </remarks>
internal sealed class ServiceOwnerPolicy : IMigration
{
    // Studio writes these in a new policy, and replaces them with the org and the name of the app when it deploys.
    private const string OrgPlaceholder = "[ORG]";
    private const string AppPlaceholder = "[APP]";

    private const string Complete = "complete";

    public string Id => "app.serviceOwnerPolicy";
    public string Name => "Service-owner policy";
    public string CleanMessage => "The policy gives the service owner the rights v9 uses";

    public void Define(MigrationBuilder migration)
    {
        var policy = migration.Edits(FormsAppFiles.Policy);
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var process = migration.Reads(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Open(policy) is not { } file)
            {
                run.Report(
                    Finding.Warning(
                        "policy.missingOwnerPolicy",
                        $"The app has no {AppPaths.Policy}, so the service owner was not given the rights v9 uses. A v9 app reads and writes its instances as the service owner.",
                        [new Evidence(AppPath.Parse(AppPaths.Policy))]
                    )
                );
                return;
            }

            var parser = new FormsPolicyParser(file.Document);
            var rules = new List<(PolicyRuleEntry Entry, PolicyRule Rule)>();
            foreach (var entry in file.Document.Rules)
            {
                if (parser.TryParse(entry, out var rule, out _))
                    rules.Add((entry, rule));
            }

            V9Application? application = null;
            if (
                run.Read(metadata) is { } metadataFile
                && new V9ApplicationMetadataParser(metadataFile.Document).TryParseApplication(out var parsed, out _)
            )
                application = parsed;

            var org = Uses(rules, PolicyAttributes.Org, OrgPlaceholder)
                ? OrgPlaceholder
                : application?.Id.Org ?? First(rules, PolicyAttributes.Org) ?? OrgPlaceholder;
            var app = Uses(rules, PolicyAttributes.App, AppPlaceholder)
                ? AppPlaceholder
                : application?.Id.App ?? First(rules, PolicyAttributes.App) ?? AppPlaceholder;
            ValueList<string> required =
                application?.AutoDeleteOnProcessEnd == true
                    ? ["read", "write", Complete, "delete"]
                    : ["read", "write", Complete];

            var denying = rules.Where(r => r.Rule.Effect == PolicyEffect.Deny).ToList();
            if (denying.Count > 0)
            {
                run.Report(
                    Finding.Manual(
                        "policy.verifyOwnerGrant",
                        $"{file.Path} has rules that deny, and the upgrade cannot tell what they take away. Check that the service owner {org} may {string.Join(", ", required)} on {org}/{app} in any task, as a v9 app does these as the service owner.",
                        [.. denying.Select(r => new Evidence(file.Path, r.Entry.Range.Start.Line, r.Rule.Id))]
                    )
                );
                return;
            }

            List<string>? endEvents = null;
            if (run.Read(process) is { } processFile)
            {
                var v9 = new V9ProcessParser(processFile.Document);
                endEvents = [];
                foreach (var entry in processFile.Document.EndEvents)
                {
                    if (v9.TryParse(entry, out var endEvent, out _))
                        endEvents.Add(endEvent.Id);
                }
            }
            else
            {
                var atEndEvents = rules
                    .Where(r => r.Rule.Resources.Any(resource => resource.Find(PolicyAttributes.EndEvent) is not null))
                    .ToList();
                if (atEndEvents.Count > 0)
                {
                    run.Report(
                        Finding.Manual(
                            "policy.checkEndEvents",
                            $"The app has no {AppPaths.Process}, so the rules in {file.Path} that hold at an end event could not be checked against the process, and do not count as giving the service owner {Complete}.",
                            [
                                new Evidence(AppPath.Parse(AppPaths.Process)),
                                .. atEndEvents.Select(r => new Evidence(
                                    file.Path,
                                    r.Entry.Range.Start.Line,
                                    r.Rule.Id
                                )),
                            ]
                        )
                    );
                }
            }

            var missing = required.Where(action => !Granted(rules, org, app, action, endEvents)).ToList();
            if (missing.Count == 0)
                return;

            var actions = string.Join(", ", missing);
            var id = new FormsPolicyWriter(file.Edit).AddRule(
                PolicyEffect.Permit,
                $"Rule added by the v8 to v9 upgrade: gives the app owner {org} the right to {actions} instances of {org}/{app} in any process state. The v9 workflow engine persists process-state transitions to Storage out-of-band as the service owner rather than in-app as the current user.",
                [PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(PolicyAttributes.Org, org))],
                [
                    PolicyAllOf.Of(
                        PolicyMatch.Equal(PolicyAttributes.Org, org),
                        PolicyMatch.Equal(PolicyAttributes.App, app)
                    ),
                ],
                [
                    .. missing.Select(action =>
                        PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(PolicyAttributes.ActionId, action))
                    ),
                ]
            );
            run.Report(
                Finding.Changed(
                    "policy.addedOwnerGrant",
                    $"Added rule {id} to {file.Path}, which gives the service owner {org} the right to {actions} on {org}/{app} in any task. A v9 app reads and writes the instance as the service owner while it moves the process on, and the process does not move on without these rights. Check the new rule.",
                    [new Evidence(file.Path, 0, id)]
                )
            );
        });
    }

    // Whether a rule that permits, and holds in any task, gives the service owner an action. Complete is done at an
    // end event, so a rule that holds at one of the end events of the process gives it too.
    private static bool Granted(
        List<(PolicyRuleEntry Entry, PolicyRule Rule)> rules,
        string org,
        string app,
        string action,
        List<string>? endEvents
    )
    {
        var subject = new Dictionary<string, string>(StringComparer.Ordinal) { [PolicyAttributes.Org] = org };
        var resource = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PolicyAttributes.Org] = org,
            [PolicyAttributes.App] = app,
        };
        List<Dictionary<string, string>> resources =
            action == Complete && endEvents is { Count: > 0 }
                ?
                [
                    .. endEvents.Select(endEvent => new Dictionary<string, string>(resource)
                    {
                        [PolicyAttributes.EndEvent] = endEvent,
                    }),
                ]
                : [resource];
        return rules.Any(r =>
            r.Rule is { Effect: PolicyEffect.Permit, HasCondition: false }
            && r.Rule.IsFor(subject) == true
            && r.Rule.Grants(action) == true
            && resources.Exists(at => r.Rule.Covers(at) == true)
        );
    }

    private static bool Uses(List<(PolicyRuleEntry Entry, PolicyRule Rule)> rules, string attributeId, string value) =>
        Resources(rules).Any(match => match.AttributeId == attributeId && match.Value == value);

    // A policy can name other service owners and apps, so this is only for when the app does not say who it is.
    private static string? First(List<(PolicyRuleEntry Entry, PolicyRule Rule)> rules, string attributeId) =>
        Resources(rules).FirstOrDefault(match => match.AttributeId == attributeId && match.Value.Length > 0)?.Value;

    private static IEnumerable<PolicyMatch> Resources(List<(PolicyRuleEntry Entry, PolicyRule Rule)> rules) =>
        rules.SelectMany(r => r.Rule.Resources).SelectMany(resource => resource.Matches);
}
