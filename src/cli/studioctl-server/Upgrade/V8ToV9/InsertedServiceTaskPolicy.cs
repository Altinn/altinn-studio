using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Gives users <c>read</c> and <c>write</c> in the PDF and eFormidling service tasks that follow a task
/// (<c>PdfTask_{T}</c> and <c>EFormidlingTask_{T}</c> after <c>T</c>), when the policy gives them those actions only in
/// that task. The upgrade puts these service tasks into the process, where v8 did their work at the end of the task.
/// </summary>
/// <remarks>
/// While an instance is in a service task, the app authorizes users against the id of that task: reading the instance
/// needs <c>read</c>, and retrying a service task that failed needs <c>write</c>. A rule that covers task <c>T</c> does
/// not cover <c>PdfTask_{T}</c>. Each user subject of a rule that grants an action in <c>T</c> must end with that
/// action in the service tasks after <c>T</c>, judged for that subject alone; an action already granted to every user
/// subject of the rule on that service task (in every task or in that task) is not added. No other action is carried
/// over, since the app runs any action a user is authorized for in the task the instance is in.
/// </remarks>
internal sealed class InsertedServiceTaskPolicy : IMigration
{
    // What a user needs while an instance is in a service task: to see it, and to retry the task when it fails.
    private static readonly string[] _actions = ["read", "write"];

    public string Id => "app.insertedServiceTaskPolicy";
    public string Name => "User access to inserted service tasks";
    public string CleanMessage => "No user rule needs to cover the service tasks after a task";

    public void Define(MigrationBuilder migration)
    {
        var policy = migration.Edits(FormsAppFiles.Policy);
        var process = migration.Reads(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } processFile)
                return;

            var following = Following(processFile);
            if (following.Count == 0)
                return;

            ValueList<Evidence> Tasks(IEnumerable<string> anchors) =>
                [
                    .. anchors.SelectMany(anchor =>
                        following[anchor]
                            .Select(task => new Evidence(processFile.Path, task.Line, task.Id))
                            .Prepend(new Evidence(processFile.Path, 0, anchor))
                    ),
                ];

            if (run.Open(policy) is not { } file)
            {
                run.Report(
                    Finding.Warning(
                        "policy.missingUserPolicy",
                        $"The app has no {AppPaths.Policy}, so users were not given read and write in the service tasks after a task.",
                        [new Evidence(AppPath.Parse(AppPaths.Policy)), .. Tasks(following.Keys)]
                    )
                );
                return;
            }

            var rules = PolicyRules.Parsed(file.Document);

            // Only a policy with a rule for a task that service tasks follow can need a rule for them.
            var anchors = following
                .Keys.Where(anchor => rules.Exists(r => r.Rule.Resources.Any(resource => TaskOf(resource) == anchor)))
                .ToList();
            if (anchors.Count == 0)
                return;

            void LeaveToAPerson(string why, (PolicyRuleEntry Entry, PolicyRule Rule) at)
            {
                var scopes = anchors.Select(anchor =>
                    $"{anchor} -> {string.Join(", ", following[anchor].Select(task => task.Id))}"
                );
                run.Report(
                    Finding.Manual(
                        "policy.extendUserRules",
                        $"{why} Left {file.Path} unchanged. Give users who can read or write in a task the same actions in the service tasks after it: {string.Join("; ", scopes)}.",
                        [new Evidence(file.Path, at.Entry.Range.Start.Line, at.Rule.Id), .. Tasks(anchors)]
                    )
                );
            }

            if (rules.Find(r => r.Rule.Effect == PolicyEffect.Deny) is { Rule: not null } denying)
            {
                LeaveToAPerson(
                    $"{file.Path} has rules that deny, and the upgrade cannot tell what they take away.",
                    denying
                );
                return;
            }

            if (rules.Find(r => r.Rule.HasCondition) is { Rule: not null } conditional)
            {
                LeaveToAPerson(
                    $"Rule {conditional.Rule.Id} in {file.Path} has a condition, which the upgrade cannot carry over or tell the effect of.",
                    conditional
                );
                return;
            }

            // A new rule names the org and the app of the rule it follows, so it is only written for a task of the app.
            var granting = rules
                .Select(r =>
                    (r.Entry, r.Rule, Actions: _actions.Where(action => r.Rule.Grants(action) == true).ToList())
                )
                .Where(r => r.Actions.Count > 0)
                .ToList();
            if (
                granting.Find(r =>
                    r.Rule.Resources.Any(resource => TaskOf(resource) is not null && !IsTaskOfApp(resource))
                ) is
                { Rule: not null } outside
            )
            {
                LeaveToAPerson(
                    $"Rule {outside.Rule.Id} in {file.Path} covers a task with more or less than the org and the app it is in.",
                    (outside.Entry, outside.Rule)
                );
                return;
            }

            var added =
                new List<(ValueList<PolicyAllOf> Subjects, ValueList<PolicyAllOf> Resources, List<string> Actions)>();
            var writer = new FormsPolicyWriter(file.Edit);
            foreach (var (entry, rule, ruleActions) in granting.Where(r => ForUsers(r.Rule)))
            {
                var userSubjects = rule.Subjects.Where(subject => !IsServiceOwner(subject)).ToList();
                bool Covered(PolicyMatch org, PolicyMatch app, string task, string action)
                {
                    var resource = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [PolicyAttributes.Org] = org.Value,
                        [PolicyAttributes.App] = app.Value,
                        [PolicyAttributes.Task] = task,
                    };
                    var matchingSubjects = rules
                        .Where(other => other.Rule.Grants(action) == true && other.Rule.Covers(resource) == true)
                        .Select(other => other.Rule.Subjects)
                        .Concat(
                            added
                                .Where(other =>
                                    other.Actions.Contains(action)
                                    && other.Resources.Any(r => r.Holds(resource) == true)
                                )
                                .Select(other => other.Subjects)
                        )
                        .ToList();
                    return rule.Subjects.Count == 0
                        ? matchingSubjects.Exists(subjects => subjects.Count == 0)
                        : userSubjects.TrueForAll(subject =>
                            matchingSubjects.Exists(subjects => CoversSubject(subjects, subject))
                        );
                }

                var byActions =
                    new List<(
                        List<string> Actions,
                        List<(PolicyMatch Org, PolicyMatch App, (string Id, int Line) Task)> Targets
                    )>();
                foreach (var resource in rule.Resources)
                {
                    if (
                        resource.Find(PolicyAttributes.Org) is { } org
                        && resource.Find(PolicyAttributes.App) is { } app
                        && TaskOf(resource) is { } anchor
                        && following.TryGetValue(anchor, out var after)
                    )
                    {
                        foreach (var task in after)
                        {
                            var missing = ruleActions.Where(action => !Covered(org, app, task.Id, action)).ToList();
                            if (missing.Count == 0)
                                continue;
                            var group = byActions.Find(g => g.Actions.SequenceEqual(missing));
                            if (group.Actions is null)
                            {
                                group = (missing, []);
                                byActions.Add(group);
                            }
                            group.Targets.Add((org, app, task));
                        }
                    }
                }

                foreach (var (actions, targets) in byActions)
                {
                    var granted = string.Join(", ", actions);
                    var tasks = string.Join(", ", targets.Select(target => target.Task.Id));
                    ValueList<PolicyAllOf> targetResources =
                    [
                        .. targets.Select(target =>
                            PolicyAllOf.Of(
                                target.Org,
                                target.App,
                                PolicyMatch.Equal(PolicyAttributes.Task, target.Task.Id)
                            )
                        ),
                    ];
                    var id = writer.AddRule(
                        PolicyEffect.Permit,
                        $"Rule added by the v8 to v9 upgrade: gives the subjects of rule {rule.Id} the right to {granted} in the service tasks the upgrade inserted after a task that rule covers.",
                        rule.SubjectGroups,
                        targetResources,
                        [
                            .. actions.Select(action =>
                                PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(PolicyAttributes.ActionId, action))
                            ),
                        ]
                    );
                    added.Add((rule.Subjects, targetResources, actions));
                    run.Report(
                        Finding.Changed(
                            "policy.addedTaskGrants",
                            $"Added rule {id} to {file.Path}, which gives the subjects of rule {rule.Id} {granted} in {tasks}: the service tasks after a task that rule covers. While an instance is in a service task, the app authorizes users against that task: reading the instance needs read, and retrying the task when it fails needs write. Check the new rule.",
                            [
                                new Evidence(file.Path, entry.Range.Start.Line, rule.Id),
                                .. targets.Select(target => new Evidence(
                                    processFile.Path,
                                    target.Task.Line,
                                    target.Task.Id
                                )),
                            ],
                            needsReview: true
                        )
                    );
                }
            }
        });
    }

    // The PDF and eFormidling service tasks that follow each task, by the id of that task.
    private static Dictionary<string, List<(string Id, int Line)>> Following(ReadFile<FormsProcessDocument> file)
    {
        var tasks = new V9ProcessGraph(file.Document).Tasks;
        var following = new Dictionary<string, List<(string Id, int Line)>>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            var anchor = task.Value;
            var pdf = PdfProcessPlanner.PdfTaskIdFor(anchor.Id);
            var send = EFormidlingServiceTasks.TaskIdFor(anchor.Id);
            var after = tasks
                .Where(t =>
                    t.Value is { Element: ProcessTaskElement.ServiceTask, TaskType: "pdf" } && t.Value.Id == pdf
                )
                .Concat(
                    tasks.Where(t =>
                        t.Value is { Element: ProcessTaskElement.ServiceTask, TaskType: "eFormidling" }
                        && t.Value.Id == send
                    )
                )
                .Select(t => (t.Value.Id, t.Entry.Range.Start.Line))
                .ToList();
            if (after.Count > 0)
                following[anchor.Id] = after;
        }

        return following;
    }

    private static string? TaskOf(PolicyAllOf resource) => resource.Find(PolicyAttributes.Task)?.Value;

    private static bool IsTaskOfApp(PolicyAllOf resource) =>
        resource.Matches.Count == 3
        && resource.Find(PolicyAttributes.Org) is not null
        && resource.Find(PolicyAttributes.App) is not null
        && resource.Find(PolicyAttributes.Task) is not null;

    // A service owner is a subject that only its org says who it is. Every other subject is a user.
    private static bool IsServiceOwner(PolicyAllOf subject) =>
        subject.Matches.All(match => match.AttributeId == PolicyAttributes.Org);

    private static bool ForUsers(PolicyRule rule) =>
        rule.Subjects.Count == 0 || rule.Subjects.Any(subject => !IsServiceOwner(subject));

    // Whether another rule's subjects apply to every requester matching a subject alternative.
    private static bool CoversSubject(ValueList<PolicyAllOf> otherSubjects, PolicyAllOf subject) =>
        otherSubjects.Count == 0
        || otherSubjects.Any(other =>
            other.Matches.All(general => subject.Matches.Any(specific => specific.Implies(general)))
        );
}
