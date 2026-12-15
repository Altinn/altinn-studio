using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;

/// <summary>
/// Ensures the app's authorization policy lets the service owner (org) perform the process
/// transitions the v9 workflow engine persists to Storage out-of-band.
///
/// Under v8, process transitions were persisted in-app under the end user's token, so many app
/// policies never granted the org anything beyond instantiate/read. Under v9 the workflow engine
/// replays each transition as the service owner, which requires at minimum <c>read</c> and
/// <c>write</c> in any process state plus <c>complete</c> at the end event, and <c>delete</c> when
/// the app deletes its instances at process end. The standard Studio policy template has rules for
/// this ("org can write ... for any states" / "org can complete ..."); this migrator detects apps
/// whose policy lacks the equivalent grants and inserts a single rule with the missing actions,
/// using a minimal textual diff.
///
/// Process transitions need nothing task-specific: Storage always allows the app owner to commit
/// them, whatever the task's type and including a transition that abandons the task.
///
/// The same requirements are checked at build time by the ALTINNAPP0800 analyzer in
/// Altinn.App.Analyzers, which is where the authoritative reasoning lives.
///
/// <see cref="GrantSigningDataActions"/> does the same for the actions that the data types of a signing task
/// require, with the same analysis and the same insertion.
/// </summary>
internal sealed class ServiceOwnerPolicyMigrator
{
    private const string SubjectCategory = "urn:oasis:names:tc:xacml:1.0:subject-category:access-subject";
    private const string ResourceCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:resource";
    private const string ActionCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:action";
    private const string ActionAttributeId = "urn:oasis:names:tc:xacml:1.0:action:action-id";
    private const string OrgAttributeId = "urn:altinn:org";
    private const string AppAttributeId = "urn:altinn:app";
    private const string EndEventAttributeId = "urn:altinn:end-event";
    private const string StringEqual = "urn:oasis:names:tc:xacml:1.0:function:string-equal";
    private const string StringEqualIgnoreCase = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";

    /// <summary>The categories the platform reads of a rule's Target, each on its own.</summary>
    private static readonly string[] _categories = [SubjectCategory, ResourceCategory, ActionCategory];

    /// <summary>
    /// What a policy can name the org and the app by, which Designer replaces when the app is deployed. A grant
    /// to the app owner is read with the upper case ones only, as the ALTINNAPP0800 build check reads them: a
    /// rule that check does not count has to be added for the app to build.
    /// </summary>
    private static readonly string[] _orgPlaceholders = ["[ORG]", "[org]"];
    private static readonly string[] _appPlaceholders = ["[APP]", "[app]"];

    /// <summary>
    /// Actions the engine needs in any process state (read/write) and at the end event (complete).
    /// <c>complete</c> is required unconditionally rather than only for apps that confirm instances at
    /// process end, so a migrated policy ends up with the same org rules a freshly generated v9 app
    /// has - and service owners generally want to confirm received instances anyway.
    /// </summary>
    private static readonly string[] _requiredActions = ["read", "write", "complete"];

    private readonly string _projectFolder;

    public ServiceOwnerPolicyMigrator(string projectFolder)
    {
        _projectFolder = projectFolder;
    }

    /// <summary>
    /// Plans the migration. The result carries any warnings, plus a to-do per piece of work left for the
    /// developer (e.g. the analysis was inconclusive, or a required grant could not be inserted). No
    /// warnings and no to-dos means the policy already covered everything.
    /// </summary>
    public Task<MigrationResult> Plan() =>
        Grant(_workflowEngine, autoDelete => autoDelete ? [.. _requiredActions, "delete"] : _requiredActions);

    /// <summary>
    /// Makes sure the policy grants the service owner <paramref name="actions"/>: the actions that the data types
    /// a signing task keeps its signatures and signee states in require to read and to write. The app reads and
    /// writes those data types as the service owner. Unlike <see cref="Plan"/>, a policy that could not be
    /// read leaves a to-do, since the data types require the actions whether or not the policy grants them.
    /// </summary>
    public Task<MigrationResult> GrantSigningDataActions(IReadOnlyList<SigningDataAction> actions)
    {
        var names = actions.Select(action => action.Action).ToList();
        return Grant(SigningData(actions, names), _ => names);
    }

    /// <param name="actions">
    /// From whether the app deletes its instances at process end, which the application metadata says.
    /// </param>
    private async Task<MigrationResult> Grant(Purpose purpose, Func<bool, IReadOnlyList<string>> actions)
    {
        var policyFile = UpgradeApp.Find(_projectFolder, AppPaths.Policy);
        if (policyFile is null)
        {
            var notFound = $"Could not find config/authorization/policy.xml; skipped {purpose.Name}.";
            UpgradeEvidence[] missingFile = [UpgradeEvidence.File(AppPaths.Policy)];
            return new MigrationResult(
                findings:
                [
                    purpose.SkippedLeavesWork
                        ? UpgradeFinding.Manual(
                            purpose.Code("missingOwnerPolicy"),
                            $"{notFound} {purpose.ManualFix}",
                            missingFile
                        )
                        // There is no policy edit to finish when the file is absent.
                        : UpgradeFinding.Warning(purpose.Code("missingOwnerPolicy"), notFound, missingFile),
                ]
            );
        }

        if (!AppFileText.TryDecode(await File.ReadAllBytesAsync(policyFile), out var text, out var hadBom))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        purpose.Code("ownerEncoding"),
                        $"{Path.GetFileName(AppPaths.Policy)} is not valid UTF-8 (it may use a legacy encoding such as "
                            + $"ISO-8859-1); skipped {purpose.Name}. Convert the file to UTF-8 and re-run the upgrade.",
                        [UpgradeEvidence.File(AppPaths.Policy)]
                    ),
                ]
            );
        }

        XElement root;
        try
        {
            var doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
            if (doc.Root is null || doc.Root.Name.LocalName != "Policy")
            {
                return new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Manual(
                            purpose.Code("ownerRoot"),
                            $"policy.xml does not contain a <Policy> root element; skipped {purpose.Name}."
                                + (purpose.SkippedLeavesWork ? $" {purpose.ManualFix}" : ""),
                            [UpgradeEvidence.File(AppPaths.Policy, symbol: "Policy")]
                        ),
                    ]
                );
            }
            root = doc.Root;
        }
        catch (XmlException error)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        purpose.Code("ownerXml"),
                        $"Could not parse {Path.GetFileName(AppPaths.Policy)} ({error.Message}); skipped "
                            + $"{purpose.Name}. {purpose.ManualFix}",
                        [UpgradeEvidence.File(AppPaths.Policy, error.LineNumber)]
                    ),
                ]
            );
        }

        var (org, app, namedOrg, namedApp, autoDelete) = await ResolveOrgAndAppValues(root);
        var required = actions(autoDelete);

        var processEndEvents = EndEventIds();
        var endEventIds = purpose.CompletesAtEndEvent ? processEndEvents : null;
        Request RequestFor(string action) => new(org, app, action, endEventIds, namedOrg, namedApp);

        var findings = new List<UpgradeFinding>();
        void ReportRulesThatCanGrantOthers()
        {
            if (purpose.OwnerOnly is not { } ownerOnly)
                return;

            foreach (var action in required)
            {
                var rules = RulesThatCanGrantOthers(root, RequestFor(action));
                if (rules.Count == 0)
                    continue;

                findings.Add(
                    UpgradeFinding.Manual(
                        purpose.Code("grantsOthers"),
                        $"In policy.xml, rule(s) {string.Join(", ", rules)} can grant the action '{action}' on "
                            + $"{org}/{app} to others than the app owner '{org}'. {ownerOnly(action)}",
                        [UpgradeEvidence.File(AppPaths.Policy, symbol: "Rule")]
                    )
                );
            }
        }

        // The grant check recognizes Permit rules. Deny rules can override them.
        var denyRules = root.Elements()
            .Where(element =>
                element.Name.LocalName == "Rule"
                && string.Equals(element.Attribute("Effect")?.Value, "Deny", StringComparison.OrdinalIgnoreCase)
            )
            .Select(rule => UpgradeEvidence.File(AppPaths.Policy, ((IXmlLineInfo)rule).LineNumber, "Rule"))
            .ToList();
        if (denyRules.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    purpose.Code("verifyOwnerGrant"),
                    "policy.xml contains one or more Deny rules, which this migration cannot evaluate "
                        + "statically; the analysis of the app owner's rights is inconclusive and no rule was "
                        + $"inserted. Please verify manually that the app owner '{org}' is permitted (and "
                        + $"not denied) the action(s) [{string.Join(", ", required)}] on "
                        + $"{org}/{app}, {purpose.Requirement}.",
                    denyRules
                )
            );
            ReportRulesThatCanGrantOthers();
            return new MigrationResult(findings);
        }

        if (purpose.CompletesAtEndEvent && processEndEvents is null && required.Contains("complete"))
        {
            var scoped = root.Descendants()
                .Where(e => e.Name.LocalName == "Match" && MatchTargets(e, EndEventAttributeId, ResourceCategory))
                .ToList();
            if (scoped.Count > 0)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        purpose.Code("checkEndEvents"),
                        "Could not read config/process/process.bpmn, so end-event-scoped grants in policy.xml "
                            + "could not be verified against the process and were not counted when checking the "
                            + "app owner's rights.",
                        [
                            new(AppPaths.Process),
                            .. scoped.Select(match =>
                                UpgradeEvidence.File(
                                    AppPaths.Policy,
                                    ((IXmlLineInfo)match).LineNumber,
                                    EndEventAttributeId
                                )
                            ),
                        ]
                    )
                );
            }
        }

        // The inserted rule matches an action whatever its case.
        var missing = required
            .Where(action => !IsActionGrantedToOrg(root, RequestFor(action)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        WorkspaceEdit? replacement = null;
        if (missing.Count > 0)
        {
            var edit = PolicyRuleInsertion.Propose(
                text,
                root,
                1,
                layout =>
                    BuildRuleXml(
                        layout.Prefix,
                        layout.RuleIds[0],
                        purpose.RuleDescription(org, app, missing),
                        org,
                        app,
                        missing,
                        indent: "  ",
                        layout.Newline
                    )
            );
            if (edit is PolicyEdit.Proposed proposed)
            {
                replacement = AppFile.ReplaceText(policyFile, text, proposed.Text, hadBom);
                findings.Add(
                    UpgradeFinding.Warning(
                        purpose.Code("addedOwnerGrant"),
                        $"Added a policy rule granting the app owner '{org}' the action(s) "
                            + $"[{string.Join(", ", missing)}] on {org}/{app} in any process state. "
                            + $"{purpose.Reason} Please review the new rule.",
                        [UpgradeEvidence.File(AppPaths.Policy, symbol: "Rule")]
                    )
                );
            }
            else if (edit is PolicyEdit.Refused refused)
            {
                var site = UpgradeEvidence.File(AppPaths.Policy, refused.Line, "Rule");
                findings.Add(
                    UpgradeFinding.Warning(purpose.Code("addOwnerGrant"), GrantFailure(missing, refused), [site])
                );
                findings.Add(
                    UpgradeFinding.Manual(
                        purpose.Code("addOwnerGrant"),
                        "Grant is still missing and must be added by hand. See warning above.",
                        [site]
                    )
                );
            }
        }

        ReportRulesThatCanGrantOthers();
        return new MigrationResult(findings, replacement is null ? [] : [replacement]);
    }

    private static string GrantFailure(IReadOnlyList<string> actions, PolicyEdit.Refused failure) =>
        failure.Reason switch
        {
            PolicyEditFailure.NoInsertionPoint =>
                "Could not find an insertion point in policy.xml. Please grant the app owner the action(s) "
                    + $"[{string.Join(", ", actions)}] manually.",
            PolicyEditFailure.InvalidXml =>
                $"Inserting the service-owner rule into {Path.GetFileName(AppPaths.Policy)} would produce invalid XML "
                    + $"({failure.Diagnostic}). Left the file unchanged - please grant the app owner the action(s) "
                    + $"[{string.Join(", ", actions)}] manually.",
            PolicyEditFailure.MissingInsertedRule =>
                $"Could not insert the service-owner rule into {Path.GetFileName(AppPaths.Policy)} safely (the "
                    + "insertion point appears to be inside a comment or other non-element content). Left the "
                    + $"file unchanged - please grant the app owner the action(s) [{string.Join(", ", actions)}] "
                    + "manually.",
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

    private static readonly Purpose _workflowEngine = new(
        Topic: "policy",
        Name: "service-owner policy migration",
        ManualFix: "Please verify the org has read/write/complete rights manually.",
        SkippedLeavesWork: false,
        CompletesAtEndEvent: true,
        OwnerOnly: null,
        Requirement: "as the v9 workflow engine requires",
        Reason: "The v9 workflow engine reads and writes the instance as the service owner while it moves "
            + "the process on, so these rights are required for the process to advance.",
        RuleDescription: (org, app, actions) =>
            $"gives the app owner {org} the right to {string.Join(", ", actions)} instances of {org}/{app} in any "
            + "process state. The v9 workflow engine persists process-state transitions to Storage out-of-band as "
            + "the service owner rather than in-app as the current user."
    );

    private static Purpose SigningData(IReadOnlyList<SigningDataAction> actions, IReadOnlyList<string> names)
    {
        const string require =
            "The data types a signing task keeps its signatures and signee states in require the action";
        const string ownerOnly = "when the policy grants the action to the service owner only.";
        var listed = string.Join(", ", names);
        return new(
            Topic: "signingPolicy",
            Name: $"granting the service owner the action(s) [{listed}]",
            ManualFix: $"Grant the action(s) [{listed}] to the service owner in policy.xml: the data types a signing "
                + "task keeps its signatures and signee states in require them, and the app reads and writes those "
                + "data types as the service owner.",
            SkippedLeavesWork: true,
            CompletesAtEndEvent: false,
            OwnerOnly: name =>
                actions.First(action => action.Action == name) switch
                {
                    { ToWrite: false } => $"{require} to read, which keeps the stored data to the app {ownerOnly} The "
                        + "stored data holds national identity numbers. If users are to read it, see that the rule(s) "
                        + "grant the action to those users and the service owner only. If not, name an action of "
                        + "their own in actionRequiredToRead of those data types.",
                    { ToRead: false } => $"{require} to write, which leaves writing that data to the app {ownerOnly} "
                        + "Name an action of their own in actionRequiredToWrite of those data types.",
                    _ => $"{require} to read and to write, which keeps that data to the app {ownerOnly} Name an "
                        + "action of their own in actionRequiredToRead and actionRequiredToWrite of those data types. "
                        + "If users are to read the stored data, which holds national identity numbers, name a "
                        + "separate action in actionRequiredToRead and grant that one to those users and the service "
                        + "owner.",
                },
            Requirement: "which the app needs to read and write the signatures and signee states of its signing tasks",
            Reason: "The data types a signing task keeps its signatures and signee states in require these actions, "
                + "and the app reads and writes them as the service owner.",
            RuleDescription: (org, app, granted) =>
                $"grants the app owner {org} the action(s) {string.Join(", ", granted)} on {org}/{app} in any "
                + "process state. The data types a signing task keeps its signatures and signee states in require "
                + "them, and the app reads and writes those data types as the service owner."
        );
    }

    /// <summary>What a grant to the service owner is for, in the words of the messages and the inserted rule.</summary>
    /// <param name="Topic">The topic of the codes of the findings.</param>
    /// <param name="Name">What a run that could not read the policy says it skipped.</param>
    /// <param name="ManualFix">What to do by hand when the policy could not be read.</param>
    /// <param name="SkippedLeavesWork">
    /// Whether a policy that is missing or has no Policy root leaves work for the developer.
    /// </param>
    /// <param name="CompletesAtEndEvent">
    /// Whether <c>complete</c> is only used at an end event, so that a grant of it scoped to an end event of the
    /// process counts. The data of a signing task is read and written while a task is active, so there only a
    /// grant that holds in any process state counts.
    /// </param>
    /// <param name="OwnerOnly">
    /// Why an action is for the service owner only and what to do when a rule can grant it to others, or null
    /// when others may have the actions too.
    /// </param>
    /// <param name="Requirement">Ends the request to check a policy with Deny rules by hand.</param>
    /// <param name="Reason">Why the rule was added, for the upgrade's output.</param>
    /// <param name="RuleDescription">
    /// What the inserted rule does and why, from the org, the app and the actions, for the rule's Description.
    /// </param>
    private sealed record Purpose(
        string Topic,
        string Name,
        string ManualFix,
        bool SkippedLeavesWork,
        bool CompletesAtEndEvent,
        Func<string, string>? OwnerOnly,
        string Requirement,
        string Reason,
        Func<string, string, IReadOnlyList<string>, string> RuleDescription
    )
    {
        public string Code(string action) => $"{Topic}.{action}";
    }

    /// <summary>An action that the data types of a signing task require, and what they require it for.</summary>
    internal sealed record SigningDataAction(string Action, bool ToRead, bool ToWrite);

    /// <summary>
    /// Determines the org/app values to check grants for and to use in the inserted rule.
    /// Studio-generated policies use the <c>[ORG]</c>/<c>[APP]</c> template placeholders (substituted
    /// at deploy time); when the policy uses them anywhere, so do we. Otherwise the authoritative
    /// source is applicationmetadata.json - a policy can legally mention other orgs (e.g. a cross-org
    /// data-access rule), so scanning the policy for "the" org risks picking the wrong one. Only when
    /// neither is available do we fall back to the first value the policy uses, then the placeholders.
    /// </summary>
    private async Task<(
        string Org,
        string App,
        string? NamedOrg,
        string? NamedApp,
        bool AutoDelete
    )> ResolveOrgAndAppValues(XElement root)
    {
        // Read unconditionally: the metadata also tells us whether the app deletes its instances at
        // process end, which the placeholder shortcut below would otherwise skip.
        var (metadataOrg, metadataApp, autoDelete) = await GetOrgAndAppFromApplicationMetadata();

        // Resolved per attribute rather than as a pair: a hand-edited policy can carry the org
        // placeholder next to a substituted app value (or the reverse), and assuming both follow the
        // same convention would compare a substituted value against a placeholder, fail the resource
        // match, and insert a rule for grants the policy already makes.
        var org = HasMatchWithValue(root, OrgAttributeId, ResourceCategory, "[ORG]")
            ? "[ORG]"
            : metadataOrg ?? FindFirstMatchValue(root, OrgAttributeId, ResourceCategory) ?? "[ORG]";

        var app = HasMatchWithValue(root, AppAttributeId, ResourceCategory, "[APP]")
            ? "[APP]"
            : metadataApp ?? FindFirstMatchValue(root, AppAttributeId, ResourceCategory) ?? "[APP]";

        return (org, app, metadataOrg, metadataApp, autoDelete);
    }

    private async Task<(string? Org, string? App, bool AutoDelete)> GetOrgAndAppFromApplicationMetadata()
    {
        var metadataFile = UpgradeApp.Find(_projectFolder, AppPaths.Metadata);
        if (metadataFile is null)
            return (null, null, false);

        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(metadataFile), AppJsonOptions.Document);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return (null, null, false);

            var org = Property(doc.RootElement, "org") is { } orgProp ? StringOrNull(orgProp) : null;

            // An app that deletes its own instances at process end does so as the service owner, so
            // the org needs 'delete' too.
            var autoDelete = Property(doc.RootElement, "autoDeleteOnProcessEnd") is { ValueKind: JsonValueKind.True };

            // "id" is "org/app"; it is also the org fallback when the dedicated field is missing.
            string? app = null;
            if (
                Property(doc.RootElement, "id") is { } idProp
                && StringOrNull(idProp) is { } id
                && id.IndexOf('/', StringComparison.Ordinal) is var slash and > 0
                && slash < id.Length - 1
            )
            {
                org ??= id[..slash];
                app = id[(slash + 1)..];
            }

            return (
                string.IsNullOrWhiteSpace(org) ? null : org,
                string.IsNullOrWhiteSpace(app) ? null : app,
                autoDelete
            );
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return (null, null, false);
        }
    }

    /// <summary>
    /// The property as the app reads it: the name matched without regard to case, and the last of a duplicate.
    /// </summary>
    private static JsonElement? Property(JsonElement element, string name)
    {
        JsonElement? found = null;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                found = property.Value;
        }

        return found;
    }

    private static string? StringOrNull(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool HasMatchWithValue(XElement root, string attributeId, string category, string value) =>
        root.Descendants()
            .Where(e => e.Name.LocalName == "Match")
            .Any(m =>
                MatchTargets(m, attributeId, category) && string.Equals(MatchValue(m), value, StringComparison.Ordinal)
            );

    private static string? FindFirstMatchValue(XElement root, string attributeId, string category)
    {
        foreach (var match in root.Descendants().Where(e => e.Name.LocalName == "Match"))
        {
            if (MatchTargets(match, attributeId, category) && MatchValue(match) is { Length: > 0 } value)
                return value;
        }

        return null;
    }

    /// <summary>
    /// The request a grant is checked against: the app owner as subject, this app as the resource and one action.
    /// </summary>
    /// <param name="EndEventIds">
    /// The end events of the process, when <paramref name="Action"/> is <c>complete</c> at an end event. Null when
    /// the request is made while a task is active, or when the process could not be read.
    /// </param>
    /// <param name="NamedOrg">The org that applicationmetadata.json names, which a rule can name in place of <c>[ORG]</c></param>
    /// <param name="NamedApp">The app that applicationmetadata.json names, which a rule can name in place of <c>[APP]</c></param>
    private sealed record Request(
        string Org,
        string App,
        string Action,
        IReadOnlySet<string>? EndEventIds,
        string? NamedOrg = null,
        string? NamedApp = null
    )
    {
        /// <summary>
        /// Whether <paramref name="value"/> can name the app owner: by a placeholder, in the two cases Designer
        /// replaces, or written out, compared as the Match compares it.
        /// </summary>
        public bool CanBeOrg(string? value, StringComparison comparison) =>
            Names(value, comparison, _orgPlaceholders, Org, NamedOrg);

        /// <summary>Whether <paramref name="value"/> can name this app, as <see cref="CanBeOrg"/> does for the org.</summary>
        public bool CanBeApp(string? value, StringComparison comparison) =>
            Names(value, comparison, _appPlaceholders, App, NamedApp);

        private static bool Names(
            string? value,
            StringComparison comparison,
            string[] placeholders,
            string resolved,
            string? named
        ) =>
            value is not null
            && (
                placeholders.Contains(value, StringComparer.Ordinal)
                || string.Equals(value, resolved, comparison)
                || (named is not null && string.Equals(value, named, comparison))
            );
    }

    /// <summary>
    /// Checks whether some Permit rule grants the action of <paramref name="request"/> to the org subject for
    /// this app's resources, by evaluating each rule's Target against the request. Rules scoped to a specific
    /// task (<c>urn:altinn:task</c>) never count: every required action is needed in any process state.
    /// End-event scoping counts for <c>complete</c> when the Match names an end event that actually exists in
    /// the process, since the workflow engine only uses that action at end events (this is how the standard
    /// template grants it).
    /// </summary>
    private static bool IsActionGrantedToOrg(XElement root, Request request)
    {
        foreach (var rule in root.Elements().Where(e => e.Name.LocalName == "Rule"))
        {
            if (!string.Equals(rule.Attribute("Effect")?.Value, "Permit", StringComparison.OrdinalIgnoreCase))
                continue;

            // A Condition narrows the rule in ways we cannot evaluate statically.
            if (rule.Elements().Any(e => e.Name.LocalName == "Condition"))
                continue;

            if (TargetApplies(rule, request))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the Target of <paramref name="rule"/> applies to <paramref name="request"/>. A Target is read in
    /// two ways, and a grant counts only when it applies in both: as XACML defines it
    /// (<see cref="AppliesByAnyOf"/>), and as the platform reads it (<see cref="AppliesByCategory"/>). The two
    /// agree for a Target with one AnyOf for each of subject, resource and action, which is what Studio writes.
    /// A missing Target applies to any request. The Target of the Policy element itself is not read: the
    /// platform decides from the rules alone.
    /// </summary>
    private static bool TargetApplies(XElement rule, Request request) =>
        AppliesByAnyOf(rule, request, MatchSatisfied) && AppliesByCategory(rule, request, MatchSatisfied);

    /// <summary>XACML: every AnyOf has an AllOf whose Matches are all satisfied.</summary>
    private static bool AppliesByAnyOf(XElement rule, Request request, Func<XElement, Request, bool> matchSatisfied)
    {
        var target = rule.Elements().FirstOrDefault(e => e.Name.LocalName == "Target");
        return target is null
            || target
                .Elements()
                .Where(e => e.Name.LocalName == "AnyOf")
                .All(anyOf =>
                    anyOf
                        .Elements()
                        .Where(e => e.Name.LocalName == "AllOf")
                        .Any(allOf =>
                            allOf
                                .Elements()
                                .Where(e => e.Name.LocalName == "Match")
                                .All(match => matchSatisfied(match, request))
                        )
                );
    }

    /// <summary>
    /// The platform (XacmlRule.MatchAttributes in Altinn.Authorization.ABAC): one category at a time, for
    /// subject, resource and action. A category applies when no Match in the Target is of it, or when some AllOf
    /// has Matches of it that are all satisfied. Which AnyOf an AllOf is in does not count, nor do the Matches
    /// of other categories in the same AllOf.
    /// </summary>
    private static bool AppliesByCategory(XElement rule, Request request, Func<XElement, Request, bool> matchSatisfied)
    {
        var target = rule.Elements().FirstOrDefault(e => e.Name.LocalName == "Target");
        if (target is null)
            return true;

        var allOfs = target
            .Elements()
            .Where(e => e.Name.LocalName == "AnyOf")
            .Elements()
            .Where(e => e.Name.LocalName == "AllOf")
            .Select(allOf => allOf.Elements().Where(e => e.Name.LocalName == "Match").ToList())
            .ToList();
        return Array.TrueForAll(
            _categories,
            category =>
            {
                var ofCategory = allOfs
                    .Select(matches => matches.FindAll(match => MatchCategory(match) == category))
                    .Where(matches => matches.Count > 0)
                    .ToList();
                return ofCategory.Count == 0
                    || ofCategory.Exists(matches => matches.TrueForAll(match => matchSatisfied(match, request)));
            }
        );
    }

    private static string? MatchCategory(XElement match) =>
        match.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeDesignator")?.Attribute("Category")?.Value;

    /// <summary>
    /// Whether a single Match is satisfied by <paramref name="request"/>. Matches on attributes the request
    /// does not carry (roles, party types, custom attributes, ...) are unsatisfied, so a rule constrained by
    /// them is conservatively not counted as a grant. The same goes for a Match with another function than the
    /// two string equalities: <c>string-equal</c> compares case as written, and only
    /// <c>string-equal-ignore-case</c> folds it.
    /// </summary>
    private static bool MatchSatisfied(XElement match, Request request)
    {
        var designator = match.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeDesignator");
        var attributeId = designator?.Attribute("AttributeId")?.Value;
        var category = designator?.Attribute("Category")?.Value;
        StringComparison? function = match.Attribute("MatchId")?.Value switch
        {
            StringEqual => StringComparison.Ordinal,
            StringEqualIgnoreCase => StringComparison.OrdinalIgnoreCase,
            _ => null,
        };
        if (attributeId is null || category is null || function is not { } comparison)
            return false;

        bool ValueIs(string expected) => string.Equals(MatchValue(match), expected, comparison);

        return (category, attributeId) switch
        {
            (SubjectCategory, OrgAttributeId) => ValueIs(request.Org),
            (ResourceCategory, OrgAttributeId) => ValueIs(request.Org),
            (ResourceCategory, AppAttributeId) => ValueIs(request.App),
            (ActionCategory, ActionAttributeId) => ValueIs(request.Action),
            // 'complete' only happens at an end event, so end-event scoping does not narrow it -
            // but only when the Match names an end event the process actually has.
            (ResourceCategory, EndEventAttributeId) => request.Action == "complete"
                && request.EndEventIds is { } endEventIds
                && endEventIds.Any(ValueIs),
            _ => false,
        };
    }

    /// <summary>
    /// The Permit rules that can apply when someone other than the app owner asks for the action of
    /// <paramref name="request"/> on this app, by rule id. A rule counts unless its Target rules it out in both
    /// ways of reading it (see <see cref="TargetApplies"/>), so one with a Condition, or one scoped to a task or
    /// by an attribute this analysis does not model, counts too.
    /// </summary>
    private static List<string> RulesThatCanGrantOthers(XElement root, Request request)
    {
        return
        [
            .. root.Elements()
                .Where(e => e.Name.LocalName == "Rule")
                .Select((rule, index) => (Rule: rule, Number: index + 1))
                .Where(rule =>
                    string.Equals(rule.Rule.Attribute("Effect")?.Value, "Permit", StringComparison.OrdinalIgnoreCase)
                    && (
                        AppliesByAnyOf(rule.Rule, request, MatchCanHoldForOthers)
                        || AppliesByCategory(rule.Rule, request, MatchCanHoldForOthers)
                    )
                )
                .Select(rule =>
                    rule.Rule.Attribute("RuleId")?.Value is { Length: > 0 } id ? $"'{id}'" : $"number {rule.Number}"
                ),
        ];
    }

    /// <summary>
    /// Whether a single Match can hold for a request for the action on this app from someone other than the app
    /// owner. Only a Match that names the app owner as subject, another org or app as the resource, or another
    /// action rules that out, and only with one of the two string equalities: what another function accepts is
    /// not known. The org and the app can be named by placeholder, in either case, and written out.
    /// </summary>
    private static bool MatchCanHoldForOthers(XElement match, Request request)
    {
        var designator = match.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeDesignator");
        var value = MatchValue(match);
        StringComparison? function = match.Attribute("MatchId")?.Value switch
        {
            StringEqual => StringComparison.Ordinal,
            StringEqualIgnoreCase => StringComparison.OrdinalIgnoreCase,
            _ => null,
        };
        return (designator?.Attribute("Category")?.Value, designator?.Attribute("AttributeId")?.Value) switch
        {
            (SubjectCategory, OrgAttributeId) => function is null
                || !request.CanBeOrg(value, StringComparison.OrdinalIgnoreCase),
            (ResourceCategory, OrgAttributeId) => function is not { } comparison || request.CanBeOrg(value, comparison),
            (ResourceCategory, AppAttributeId) => function is not { } comparison || request.CanBeApp(value, comparison),
            (ActionCategory, ActionAttributeId) => function is not { } comparison
                || string.Equals(value, request.Action, comparison),
            _ => true,
        };
    }

    private static bool MatchTargets(XElement match, string attributeId, string category)
    {
        var designator = match.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeDesignator");
        return designator?.Attribute("AttributeId")?.Value == attributeId
            && designator.Attribute("Category")?.Value == category;
    }

    private static string? MatchValue(XElement match) =>
        match.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeValue")?.Value;

    private static string BuildRuleXml(
        string p,
        string ruleId,
        string description,
        string org,
        string app,
        IReadOnlyList<string> actions,
        string indent,
        string newline
    )
    {
        const string stringDataType = "http://www.w3.org/2001/XMLSchema#string";

        var sb = new StringBuilder();
        void Line(int depth, string s)
        {
            for (var i = 0; i < depth; i++)
                sb.Append(indent);
            sb.Append(s).Append(newline);
        }

        void Match(int depth, string matchId, string value, string attributeId, string category)
        {
            Line(depth, $"<{p}Match MatchId=\"{matchId}\">");
            Line(depth + 1, $"<{p}AttributeValue DataType=\"{stringDataType}\">{Escape(value)}</{p}AttributeValue>");
            Line(
                depth + 1,
                $"<{p}AttributeDesignator AttributeId=\"{attributeId}\" Category=\"{category}\" "
                    + $"DataType=\"{stringDataType}\" MustBePresent=\"false\"/>"
            );
            Line(depth, $"</{p}Match>");
        }

        Line(1, $"<{p}Rule RuleId=\"{ruleId}\" Effect=\"Permit\">");
        Line(2, $"<{p}Description>Rule added by the v8 to v9 upgrade: {Escape(description)}</{p}Description>");
        Line(2, $"<{p}Target>");

        Line(3, $"<{p}AnyOf>");
        Line(4, $"<{p}AllOf>");
        Match(5, StringEqualIgnoreCase, org, OrgAttributeId, SubjectCategory);
        Line(4, $"</{p}AllOf>");
        Line(3, $"</{p}AnyOf>");

        Line(3, $"<{p}AnyOf>");
        Line(4, $"<{p}AllOf>");
        Match(5, StringEqual, org, OrgAttributeId, ResourceCategory);
        Match(5, StringEqual, app, AppAttributeId, ResourceCategory);
        Line(4, $"</{p}AllOf>");
        Line(3, $"</{p}AnyOf>");

        Line(3, $"<{p}AnyOf>");
        foreach (var action in actions)
        {
            Line(4, $"<{p}AllOf>");
            Match(5, StringEqualIgnoreCase, action, ActionAttributeId, ActionCategory);
            Line(4, $"</{p}AllOf>");
        }
        Line(3, $"</{p}AnyOf>");

        Line(2, $"</{p}Target>");
        sb.Append(indent).Append("</").Append(p).Append("Rule>");

        return sb.ToString();

        // The actions a data type requires are the app's own text.
        static string Escape(string text) => new XText(text).ToString();
    }

    /// <summary>
    /// Loads the facts about the process that the grant evaluation needs: the end-event ids, to
    /// verify end-event-scoped 'complete' grants against real end events. Returns null when the
    /// process file is missing or unreadable.
    /// </summary>
    private IReadOnlySet<string>? EndEventIds()
    {
        var processFile = UpgradeApp.Find(_projectFolder, AppPaths.Process);
        if (processFile is null)
            return null;

        if (!AppFileText.TryDecode(File.ReadAllBytes(processFile), out var processText, out _))
            return null;

        XDocument processDoc;
        try
        {
            processDoc = XDocument.Parse(processText);
        }
        catch (XmlException)
        {
            return null;
        }

        return processDoc
            .Descendants()
            .Where(e => e.Name.LocalName == "endEvent")
            .Select(e => e.Attribute("id")?.Value)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }
}
