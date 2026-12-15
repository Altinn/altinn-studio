using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Gives users <c>read</c> and <c>write</c> in the PDF and eFormidling service tasks that follow a task
/// (<c>PdfTask_{T}</c> and <c>EFormidlingTask_{T}</c> after <c>T</c>), when the policy gives them those actions only in
/// that task. The upgrade puts these service tasks into the process, where v8 did their work at the end of the task.
/// </summary>
/// <remarks>
/// While an instance is in a service task, the app authorizes users against the id of that task: reading the instance
/// needs <c>read</c>, and retrying a service task that failed needs <c>write</c>. A rule that covers task <c>T</c> does
/// not cover <c>PdfTask_{T}</c>. A rule that gives users an action in every task covers it, and then nothing is added.
/// Otherwise each rule that gives users an action in <c>T</c> gets a new rule for its subjects with that action in the
/// service tasks after <c>T</c>. No other action is carried over, since the app runs any action a user is authorized for
/// in the task the instance is in.
/// </remarks>
internal sealed class InsertedServiceTaskPolicy : IMigration
{
    // What a user needs while an instance is in a service task: to see it, and to retry the task when it fails.
    private static readonly string[] _actions = ["read", "write"];

    private static readonly (string IdPrefix, string TaskType)[] _serviceTasks =
    [
        ("PdfTask_", "pdf"),
        ("EFormidlingTask_", "eFormidling"),
    ];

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

            var parser = new FormsPolicyParser(file.Document);
            var rules = new List<(PolicyRuleEntry Entry, PolicyRule Rule)>();
            foreach (var entry in file.Document.Rules)
            {
                if (parser.TryParse(entry, out var rule, out _))
                    rules.Add((entry, rule));
            }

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
            var granting = rules.Where(r => _actions.Any(action => r.Rule.Grants(action) == true)).ToList();
            if (
                granting.Find(r =>
                    r.Rule.Resources.Any(resource => TaskOf(resource) is not null && !IsTaskOfApp(resource))
                ) is
                { Rule: not null } outside
            )
            {
                LeaveToAPerson(
                    $"Rule {outside.Rule.Id} in {file.Path} covers a task with more or less than the org and the app it is in.",
                    outside
                );
                return;
            }

            var users = granting.Where(r => ForUsers(r.Rule)).ToList();
            var uncovered = _actions
                .Where(action => !users.Exists(r => InEveryTask(r.Rule) && r.Rule.Grants(action) == true))
                .ToList();
            var writer = new FormsPolicyWriter(file.Edit);
            foreach (var (entry, rule) in users)
            {
                var actions = uncovered.Where(action => rule.Grants(action) == true).ToList();
                bool Granted(string task) =>
                    actions.TrueForAll(action =>
                        rules.Exists(other =>
                            other.Rule.Subjects == rule.Subjects
                            && other.Rule.Grants(action) == true
                            && other.Rule.Resources.Any(resource => TaskOf(resource) == task)
                        )
                    );

                var targets = new List<(PolicyMatch Org, PolicyMatch App, (string Id, int Line) Task)>();
                foreach (var resource in rule.Resources)
                {
                    if (
                        resource.Find(PolicyAttributes.Org) is { } org
                        && resource.Find(PolicyAttributes.App) is { } app
                        && TaskOf(resource) is { } anchor
                        && following.TryGetValue(anchor, out var after)
                    )
                        targets.AddRange(after.Where(task => !Granted(task.Id)).Select(task => (org, app, task)));
                }

                if (actions.Count == 0 || targets.Count == 0)
                    continue;

                var granted = string.Join(", ", actions);
                var tasks = string.Join(", ", targets.Select(target => target.Task.Id));
                var id = writer.AddRule(
                    PolicyEffect.Permit,
                    $"Rule added by the v8 to v9 upgrade: gives the subjects of rule {rule.Id} the right to {granted} in the service tasks the upgrade inserted after a task that rule covers.",
                    rule.Subjects,
                    [
                        .. targets.Select(target =>
                            PolicyAllOf.Of(
                                target.Org,
                                target.App,
                                PolicyMatch.Equal(PolicyAttributes.Task, target.Task.Id)
                            )
                        ),
                    ],
                    [
                        .. actions.Select(action =>
                            PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(PolicyAttributes.ActionId, action))
                        ),
                    ]
                );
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
                        ]
                    )
                );
            }
        });
    }

    // The PDF and eFormidling service tasks that follow each task, by the id of that task.
    private static Dictionary<string, List<(string Id, int Line)>> Following(ReadFile<FormsProcessDocument> file)
    {
        var v9 = new V9ProcessParser(file.Document);
        var tasks = new List<(V9ProcessTask Task, int Line)>();
        foreach (var entry in file.Document.Tasks)
        {
            if (v9.TryParse(entry, out var task, out _))
                tasks.Add((task, entry.Range.Start.Line));
        }

        var following = new Dictionary<string, List<(string Id, int Line)>>(StringComparer.Ordinal);
        foreach (var (anchor, _) in tasks)
        {
            var after = _serviceTasks
                .SelectMany(kind =>
                    tasks.Where(t =>
                        t.Task is { Element: ProcessTaskElement.ServiceTask } service
                        && service.Id == kind.IdPrefix + anchor.Id
                        && service.TaskType == kind.TaskType
                    )
                )
                .Select(t => (t.Task.Id, t.Line))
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
    private static bool ForUsers(PolicyRule rule) =>
        rule.Subjects.Count == 0
        || rule.Subjects.Any(subject => subject.Matches.Any(match => match.AttributeId != PolicyAttributes.Org));

    private static bool InEveryTask(PolicyRule rule) =>
        rule.Resources.Count == 0
        || rule.Resources.Any(resource =>
            resource.Matches.All(match => match.AttributeId is PolicyAttributes.Org or PolicyAttributes.App)
        );
}
