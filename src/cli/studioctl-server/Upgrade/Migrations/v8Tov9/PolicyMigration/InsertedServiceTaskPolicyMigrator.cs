using System.Text;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;

/// <summary>
/// Gives users read and write on the service tasks the upgrade inserted after a task
/// (<c>PdfTask_{T}</c>, <c>EFormidlingTask_{T}</c>) when the policy grants them those actions only in
/// task <c>T</c>.
///
/// While an instance is in a service task, the app authorizes users against that task's id: reading
/// the instance needs <c>read</c>, and retrying a failed service task needs <c>write</c>. A rule scoped
/// to <c>urn:altinn:task</c> = <c>T</c> does not match <c>PdfTask_{T}</c>. Per action, a Permit rule
/// that grants it to users for the whole app covers it, and nothing is added. Otherwise each
/// task-scoped rule that grants it gets a new rule giving its subjects only the uncovered actions on
/// the inserted tasks: the app runs any action handler the user is authorized for in the current
/// task, so no other action is copied.
/// </summary>
internal sealed class InsertedServiceTaskPolicyMigrator
{
    private const string SubjectCategory = "urn:oasis:names:tc:xacml:1.0:subject-category:access-subject";
    private const string ResourceCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:resource";
    private const string ActionCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:action";
    private const string ActionAttributeId = "urn:oasis:names:tc:xacml:1.0:action:action-id";
    private const string OrgAttributeId = "urn:altinn:org";
    private const string AppAttributeId = "urn:altinn:app";
    private const string TaskAttributeId = "urn:altinn:task";
    private const string StringDataType = "http://www.w3.org/2001/XMLSchema#string";

    /// <summary>
    /// The actions a user needs while an instance is in a service task: <c>read</c> to see the
    /// instance, <c>write</c> to retry the task when it fails.
    /// </summary>
    private static readonly string[] _serviceTaskActions = ["read", "write"];

    /// <summary>
    /// The id prefixes and task types of the service tasks the upgrade inserts after a task.
    /// </summary>
    private static readonly (string IdPrefix, string TaskType)[] _insertedServiceTasks =
    [
        ("PdfTask_", "pdf"),
        ("EFormidlingTask_", "eFormidling"),
    ];

    private readonly string _projectFolder;

    public InsertedServiceTaskPolicyMigrator(string projectFolder)
    {
        _projectFolder = projectFolder;
    }

    /// <summary>
    /// Runs the migration. The result carries a warning naming the rules added, or a to-do when the
    /// policy needs extending but could not be changed safely. No messages means nothing needed
    /// extending.
    /// </summary>
    public async Task<MigrationResult> Plan()
    {
        var insertedTasks = FindInsertedServiceTasks();
        if (insertedTasks.Count == 0)
            return new MigrationResult();

        var policyFile = UpgradeApp.Find(_projectFolder, AppPaths.Policy);
        if (policyFile is null)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Warning(
                        "policy.missingUserPolicy",
                        "Could not find config/authorization/policy.xml; skipped extending user rules.",
                        [
                            UpgradeEvidence.File(AppPaths.Policy),
                            .. insertedTasks
                                .Values.SelectMany(tasks => tasks)
                                .Select(taskId => new UpgradeEvidence(AppPaths.Process, 0, taskId)),
                        ]
                    ),
                ]
            );
        }

        MigrationResult UnreadablePolicy(int line = 0) =>
            new(
                findings:
                [
                    UpgradeFinding.Manual(
                        "policy.unreadableUserPolicy",
                        $"Could not read {Path.GetFileName(AppPaths.Policy)} as UTF-8 XML; skipped extending user rules to "
                            + "the inserted service tasks.",
                        [
                            UpgradeEvidence.File(AppPaths.Policy, line),
                            .. insertedTasks
                                .Values.SelectMany(tasks => tasks)
                                .Select(taskId => new UpgradeEvidence(AppPaths.Process, 0, taskId)),
                        ]
                    ),
                ]
            );

        if (!TextContent.TryDecode(await File.ReadAllBytesAsync(policyFile), out var decoded))
            return UnreadablePolicy();
        var text = decoded.Value;
        var hadBom = decoded.HasBom;

        XElement? root;
        try
        {
            root = XDocument.Parse(text, LoadOptions.SetLineInfo).Root;
        }
        catch (XmlException ex)
        {
            return UnreadablePolicy(ex.LineNumber);
        }

        // Only a policy that scopes rules to a task with inserted service tasks can need extending.
        var scopedAnchors = insertedTasks
            .Keys.Where(anchor =>
                root?.Descendants()
                    .Any(e =>
                        e.Name.LocalName == "Match" && AttributeIdOf(e) == TaskAttributeId && MatchValue(e) == anchor
                    ) == true
            )
            .ToList();
        if (root is null || root.Name.LocalName != "Policy" || scopedAnchors.Count == 0)
            return new MigrationResult();

        var (problem, extensions) = Analyze(root, insertedTasks);
        if (problem is { } obstacle)
            return ReviewTasks(obstacle.Message, obstacle.Evidence, scopedAnchors, insertedTasks);
        if (extensions.Count == 0)
            return new MigrationResult();

        var edit = PolicyRuleInsertion.Propose(
            text,
            root,
            extensions.Count,
            layout => BuildRulesXml(root, extensions, layout)
        );
        if (edit is PolicyEdit.Refused failure)
        {
            return ReviewTasks(
                "Could not add the rules to policy.xml safely.",
                UpgradeEvidence.File(AppPaths.Policy, failure.Line, "Rule"),
                scopedAnchors,
                insertedTasks
            );
        }

        var proposed = (PolicyEdit.Proposed)edit;
        // Having real Rule elements is necessary but not sufficient. A second analysis must
        // find no uncovered action for the same subjects and tasks.
        if (Analyze(proposed.Root, insertedTasks) is not { Problem: null, Extensions.Count: 0 })
        {
            return ReviewTasks(
                "Could not add the rules to policy.xml safely.",
                UpgradeEvidence.File(AppPaths.Policy, 0, "Rule"),
                scopedAnchors,
                insertedTasks
            );
        }

        var descriptions = extensions.Select(
            (e, index) =>
                $"added rule {proposed.RuleIds[index]} giving the subjects of rule {e.Rule.SourceLabel} {string.Join(", ", e.Actions)} on "
                + string.Join(", ", e.Targets.Select(target => target.TaskId))
        );
        var evidence = extensions
            .SelectMany(e =>
                e.Targets.Select(t => new UpgradeEvidence(AppPaths.Process, 0, t.TaskId))
                    .Prepend(UpgradeEvidence.File(AppPaths.Policy, e.Rule.SourceLine, "Rule"))
            )
            .Distinct();
        return new MigrationResult(
            findings:
            [
                UpgradeFinding.Warning(
                    "policy.addedTaskGrants",
                    "Gave users read/write on the service tasks the upgrade inserted, where policy.xml grants them "
                        + $"only per task: {string.Join("; ", descriptions)}. Please review the new rules.",
                    [.. evidence]
                ),
            ],
            edits: [AppFile.ReplaceText(policyFile, text, proposed.Text, hadBom)]
        );
    }

    private static MigrationResult ReviewTasks(
        string obstacleMessage,
        UpgradeEvidence obstacleEvidence,
        List<string> anchors,
        IReadOnlyDictionary<string, IReadOnlyList<string>> insertedTasks
    )
    {
        var scopes = anchors.Select(anchor => $"{anchor} -> {string.Join(", ", insertedTasks[anchor])}");
        var message =
            $"{obstacleMessage} Left policy.xml unchanged. Give "
            + "users who can read or write in a task the same actions on the service tasks inserted "
            + $"after it: {string.Join("; ", scopes)}.";
        var evidence = anchors.SelectMany(anchor =>
            insertedTasks[anchor]
                .Select(taskId => new UpgradeEvidence(AppPaths.Process, 0, taskId))
                .Prepend(new UpgradeEvidence(AppPaths.Process, 0, anchor))
        );
        return new MigrationResult(
            findings: [UpgradeFinding.Manual("policy.extendUserRules", message, [obstacleEvidence, .. evidence])]
        );
    }

    /// <summary>
    /// Maps each task in process.bpmn to the ids of the service tasks the upgrade inserted after it.
    /// A missing or unreadable process gives no entries.
    /// </summary>
    private Dictionary<string, IReadOnlyList<string>> FindInsertedServiceTasks()
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var processFile = UpgradeApp.Find(_projectFolder, AppPaths.Process);
        if (processFile is null)
            return result;

        if (!TextContent.TryDecode(File.ReadAllBytes(processFile), out var processDecoded))
            return result;
        var processText = processDecoded.Value;

        XDocument processDoc;
        try
        {
            processDoc = XDocument.Parse(processText);
        }
        catch (XmlException)
        {
            return result;
        }

        foreach (var process in processDoc.Root?.Elements().Where(e => e.Name.LocalName == "process") ?? [])
        {
            var tasks = process
                .Elements()
                .Where(e => e.Name.LocalName.EndsWith("task", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var anchorId in tasks.Select(t => t.Attribute("id")?.Value).OfType<string>())
            {
                var inserted = _insertedServiceTasks
                    .Where(s =>
                        tasks.Exists(t =>
                            t.Name.LocalName == "serviceTask"
                            && t.Attribute("id")?.Value == s.IdPrefix + anchorId
                            && t.Descendants().FirstOrDefault(e => e.Name.LocalName == "taskType")?.Value.Trim()
                                == s.TaskType
                        )
                    )
                    .Select(s => s.IdPrefix + anchorId)
                    .ToList();

                if (inserted.Count > 0)
                    result[anchorId] = inserted;
            }
        }

        return result;
    }

    /// <summary>
    /// Works out which rules to extend. Returns a problem instead when the policy has a shape whose
    /// effect cannot be judged statically: Deny rules, Conditions, or a read/write rule whose Target
    /// this migration does not understand.
    /// </summary>
    private static ((string Message, UpgradeEvidence Evidence)? Problem, List<Extension> Extensions) Analyze(
        XElement root,
        IReadOnlyDictionary<string, IReadOnlyList<string>> insertedTasks
    )
    {
        var ruleElements = root.Elements().Where(e => e.Name.LocalName == "Rule").ToList();
        var nonPermit = ruleElements.FindIndex(rule =>
            !string.Equals(rule.Attribute("Effect")?.Value, "Permit", StringComparison.OrdinalIgnoreCase)
        );
        if (nonPermit >= 0)
        {
            var line = ((IXmlLineInfo)ruleElements[nonPermit]).LineNumber;
            return (
                (
                    "policy.xml contains Deny rules, which this step cannot evaluate.",
                    UpgradeEvidence.File(AppPaths.Policy, line, "Rule")
                ),
                []
            );
        }
        var condition = ruleElements.FindIndex(rule =>
            rule.Elements().Any(element => element.Name.LocalName == "Condition")
        );
        if (condition >= 0)
        {
            var line = ((IXmlLineInfo)ruleElements[condition]).LineNumber;
            return (
                (
                    "policy.xml contains a rule with a Condition, which this step cannot evaluate.",
                    UpgradeEvidence.File(AppPaths.Policy, line, "Rule")
                ),
                []
            );
        }

        var rules = new List<RuleShape>();
        for (var i = 0; i < ruleElements.Count; i++)
        {
            var rule = ruleElements[i];
            var label = rule.Attribute("RuleId")?.Value ?? $"#{i + 1}";
            var line = ((IXmlLineInfo)rule).LineNumber;
            var (shape, problem) = RuleShape.Parse(rule, label, line);
            if (problem is not null)
                return (problem, []);
            if (shape is not null)
                rules.Add(shape);
        }

        var uncovered = _serviceTaskActions
            .Where(action => !rules.Exists(r => r.GrantsToUsers && r.IsAppLevel && r.Grants(action)))
            .ToList();

        var extensions = new List<Extension>();
        foreach (var rule in rules.Where(r => r.GrantsToUsers))
        {
            var actions = uncovered.Where(rule.Grants).ToList();
            bool AlreadyGranted(string taskId) =>
                actions.TrueForAll(a =>
                    rules.Exists(other =>
                        other.Grants(a)
                        && other.TaskAllOfs.Exists(o => o.TaskId == taskId)
                        && other.HasSameSubjects(rule)
                    )
                );

            var targets = rule
                .TaskAllOfs.Where(t => insertedTasks.ContainsKey(t.TaskId))
                .SelectMany(t => insertedTasks[t.TaskId].Select(taskId => (t.AllOf, TaskId: taskId)))
                .Where(t => !AlreadyGranted(t.TaskId))
                .ToList();

            if (actions.Count > 0 && targets.Count > 0)
                extensions.Add(new Extension(rule, targets, actions));
        }

        return (null, extensions);
    }

    /// <summary>
    /// Writes the new rules, indented as rules in the policy are. Each copies the subjects of the rule it
    /// extends, and takes the org and app values from its task resource, so <c>[ORG]</c>/<c>[APP]</c>
    /// placeholders survive.
    /// </summary>
    private static string BuildRulesXml(XElement root, IEnumerable<Extension> extensions, PolicyRuleLayout layout)
    {
        const string equal = "urn:oasis:names:tc:xacml:1.0:function:string-equal";
        const string equalIgnoreCase = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";
        var newline = layout.Newline;
        var ns = root.Name.Namespace;
        var prefix = root.GetPrefixOfNamespace(ns);

        XElement Match(string matchId, string value, string attributeId, string category) =>
            new(
                ns + "Match",
                new XAttribute("MatchId", matchId),
                new XElement(ns + "AttributeValue", new XAttribute("DataType", StringDataType), value),
                new XElement(
                    ns + "AttributeDesignator",
                    new XAttribute("AttributeId", attributeId),
                    new XAttribute("Category", category),
                    new XAttribute("DataType", StringDataType),
                    new XAttribute("MustBePresent", "false")
                )
            );

        XElement Resource(XElement source, string attributeId) =>
            Match(
                equal,
                MatchValue(ChildrenNamed(source, "Match").First(m => AttributeIdOf(m) == attributeId)) ?? "",
                attributeId,
                ResourceCategory
            );

        // Written inside a copy of the Policy element, so the rules use its namespace prefix and sit
        // one level in; the copy's own start and end lines are dropped.
        var policy = new XElement(
            root.Name,
            new XAttribute(string.IsNullOrEmpty(prefix) ? "xmlns" : XNamespace.Xmlns + prefix, ns.NamespaceName),
            extensions.Select(
                (e, index) =>
                    new XElement(
                        ns + "Rule",
                        new XAttribute("RuleId", layout.RuleIds[index]),
                        new XAttribute("Effect", "Permit"),
                        new XElement(
                            ns + "Description",
                            $"Rule added by the v8 to v9 upgrade: gives the subjects of rule {e.Rule.SourceLabel} the right to "
                                + $"{string.Join(", ", e.Actions)} in the service tasks the upgrade inserted after a task "
                                + "that rule covers."
                        ),
                        new XElement(
                            ns + "Target",
                            e.Rule.SubjectAnyOfs.Select(anyOf => new XElement(anyOf)),
                            new XElement(
                                ns + "AnyOf",
                                e.Targets.Select(t => new XElement(
                                    ns + "AllOf",
                                    Resource(t.AllOf, OrgAttributeId),
                                    Resource(t.AllOf, AppAttributeId),
                                    Match(equal, t.TaskId, TaskAttributeId, ResourceCategory)
                                ))
                            ),
                            new XElement(
                                ns + "AnyOf",
                                e.Actions.Select(a => new XElement(
                                    ns + "AllOf",
                                    Match(equalIgnoreCase, a, ActionAttributeId, ActionCategory)
                                ))
                            )
                        )
                    )
            )
        );

        var sb = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = newline,
        };
        using (var writer = XmlWriter.Create(sb, settings))
        {
            policy.WriteTo(writer);
        }

        var lines = sb.ToString().Split(newline);
        return string.Join(newline, lines[1..^1]);
    }

    private static string? AttributeIdOf(XElement match) =>
        ChildrenNamed(match, "AttributeDesignator").FirstOrDefault()?.Attribute("AttributeId")?.Value;

    private static string? MatchValue(XElement match) => ChildrenNamed(match, "AttributeValue").FirstOrDefault()?.Value;

    private static IEnumerable<XElement> ChildrenNamed(XElement element, string localName) =>
        element.Elements().Where(e => e.Name.LocalName == localName);

    /// <summary>A read/write rule broken down into who it grants, where, and what.</summary>
    private sealed record RuleShape(
        string SourceLabel,
        int SourceLine,
        IReadOnlyList<XElement> SubjectAnyOfs,
        IReadOnlySet<string>? Actions,
        bool IsAppLevel,
        List<(XElement AllOf, string TaskId)> TaskAllOfs
    )
    {
        /// <summary>
        /// Whether the rule grants anyone besides a service owner. An AllOf that matches only the
        /// subject's <c>urn:altinn:org</c> stands for a service owner; every other subject is a user.
        /// </summary>
        public bool GrantsToUsers =>
            SubjectAnyOfs.All(anyOf =>
                ChildrenNamed(anyOf, "AllOf")
                    .Any(allOf => !ChildrenNamed(allOf, "Match").All(m => AttributeIdOf(m) == OrgAttributeId))
            );

        /// <summary>Whether the rule grants exactly the subjects of <paramref name="other"/>.</summary>
        public bool HasSameSubjects(RuleShape other) =>
            SubjectAnyOfs.Count == other.SubjectAnyOfs.Count
            && SubjectAnyOfs.Zip(other.SubjectAnyOfs).All(pair => XNode.DeepEquals(pair.First, pair.Second));

        public bool Grants(string action) => Actions is null || Actions.Contains(action);

        private static string? CategoryOf(XElement match) =>
            ChildrenNamed(match, "AttributeDesignator").FirstOrDefault()?.Attribute("Category")?.Value;

        /// <summary>
        /// Reads a rule that can grant read or write as subject, resource and action AnyOfs. Returns no
        /// shape for any other rule, and a problem for a shape whose grants cannot be judged.
        /// </summary>
        public static (RuleShape? Shape, (string Message, UpgradeEvidence Evidence)? Problem) Parse(
            XElement rule,
            string label,
            int line
        )
        {
            var actionMatches = rule.Descendants()
                .Where(e => e.Name.LocalName == "Match" && CategoryOf(e) == ActionCategory)
                .ToList();
            if (
                actionMatches.Count > 0
                && !actionMatches.Exists(m =>
                    _serviceTaskActions.Contains(MatchValue(m)?.Trim(), StringComparer.OrdinalIgnoreCase)
                )
            )
                return (null, null);

            var subjects = new List<XElement>();
            XElement? resource = null;
            HashSet<string>? actions = null;
            var site = UpgradeEvidence.File(AppPaths.Policy, line, "Rule");
            (string Message, UpgradeEvidence Evidence) unsupportedTarget = (
                $"Rule {label} has a Target this step cannot evaluate.",
                site
            );

            foreach (var anyOf in ChildrenNamed(rule, "Target").SelectMany(t => ChildrenNamed(t, "AnyOf")))
            {
                var allOfs = ChildrenNamed(anyOf, "AllOf").Select(a => ChildrenNamed(a, "Match").ToList()).ToList();
                if (allOfs.Count == 0 || allOfs.Exists(matches => matches.Count == 0))
                    return (null, unsupportedTarget);

                switch (allOfs.SelectMany(matches => matches).Select(CategoryOf).Distinct().ToList())
                {
                    case [SubjectCategory]:
                        subjects.Add(anyOf);
                        break;
                    case [ResourceCategory] when resource is null:
                        resource = anyOf;
                        break;
                    case [ActionCategory] when actions is null:
                        if (allOfs.Exists(m => m is not [var single] || AttributeIdOf(single) != ActionAttributeId))
                            return (null, unsupportedTarget);
                        actions = allOfs
                            .Select(m => MatchValue(m[0])?.Trim() ?? "")
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        break;
                    default:
                        return (null, unsupportedTarget);
                }
            }

            var isAppLevel = resource is null;
            var taskAllOfs = new List<(XElement, string)>();
            foreach (var allOf in resource is null ? [] : ChildrenNamed(resource, "AllOf"))
            {
                var attributes = ChildrenNamed(allOf, "Match").Select(AttributeIdOf).ToList();
                var orgAndApp =
                    attributes.Count(a => a == OrgAttributeId) == 1 && attributes.Count(a => a == AppAttributeId) == 1;
                if (attributes is [_, _] && orgAndApp)
                {
                    isAppLevel = true;
                }
                else if (attributes.Contains(TaskAttributeId))
                {
                    if (attributes is not [_, _, _] || !orgAndApp)
                        return (null, ($"Rule {label} scopes a task outside an org and app resource.", site));
                    var task = ChildrenNamed(allOf, "Match").First(m => AttributeIdOf(m) == TaskAttributeId);
                    taskAllOfs.Add((allOf, MatchValue(task) ?? ""));
                }
            }

            return (new RuleShape(label, line, subjects, actions, isAppLevel, taskAllOfs), null);
        }
    }

    /// <summary>A rule to add: the rule it extends, the inserted tasks it covers and the actions it grants.</summary>
    private sealed record Extension(
        RuleShape Rule,
        List<(XElement AllOf, string TaskId)> Targets,
        IReadOnlyList<string> Actions
    );
}
