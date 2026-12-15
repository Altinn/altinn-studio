using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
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

    /// <summary>
    /// Actions the engine needs in any process state (read/write) and at the end event (complete).
    /// <c>complete</c> is required unconditionally rather than only for apps that confirm instances at
    /// process end, so a migrated policy ends up with the same org rules a freshly generated v9 app
    /// has - and service owners generally want to confirm received instances anyway.
    /// </summary>
    private static readonly ValueList<string> _requiredActions = ["read", "write", "complete"];

    private readonly UpgradeApp _app;

    public ServiceOwnerPolicyMigrator(UpgradeApp app)
    {
        _app = app;
    }

    /// <summary>
    /// Runs the migration. The result carries any warnings, plus a to-do per piece of work left for the
    /// developer (e.g. the analysis was inconclusive, or a required grant could not be inserted). No
    /// warnings and no to-dos means the policy already covered everything.
    /// </summary>
    public async Task<MigrationResult> Plan(CancellationToken token = default)
    {
        var policyFile = await _app.Read(_app.InApp(AppPaths.ProjectRelative(AppPaths.Policy)), token);
        if (policyFile is null)
        {
            // There is no policy edit to finish when the file is absent.
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Warning(
                        "policy.missingOwnerPolicy",
                        "Could not find config/authorization/policy.xml; skipped service-owner policy migration.",
                        [UpgradeEvidence.File(AppPaths.Policy)]
                    ),
                ]
            );
        }

        if (!policyFile.TryDecodeUtf8(out var decoded))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "policy.ownerEncoding",
                        $"{AppPath.Parse(AppPaths.Policy).FileName} is not valid UTF-8 (it may use a legacy encoding such as "
                            + "ISO-8859-1); skipped service-owner policy migration. Convert the file to UTF-8 and re-run "
                            + "the upgrade.",
                        [UpgradeEvidence.File(AppPaths.Policy)]
                    ),
                ]
            );
        }
        var (text, hadBom) = decoded;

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
                            "policy.ownerRoot",
                            "policy.xml does not contain a <Policy> root element; skipped service-owner policy migration.",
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
                        "policy.ownerXml",
                        $"Could not parse {AppPath.Parse(AppPaths.Policy).FileName} ({error.Message}); skipped service-owner policy "
                            + "migration. Please verify the org has read/write/complete rights manually.",
                        [UpgradeEvidence.File(AppPaths.Policy, error.LineNumber)]
                    ),
                ]
            );
        }

        var (org, app, requiredActions) = await ResolveGrant(root, token);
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
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "policy.verifyOwnerGrant",
                        "policy.xml contains one or more Deny rules, which this migration cannot evaluate "
                            + "statically; the analysis of the app owner's rights is inconclusive and no rule was "
                            + $"inserted. Please verify manually that the app owner '{org}' is permitted (and "
                            + $"not denied) the action(s) [{string.Join(", ", requiredActions)}] on "
                            + $"{org}/{app}, as the v9 workflow engine requires.",
                        denyRules
                    ),
                ]
            );
        }

        var findings = new List<UpgradeFinding>();
        WorkspaceEdit? replacement = null;
        var endEventIds = EndEventIds();
        if (endEventIds is null)
        {
            var scoped = root.Descendants()
                .Where(e => e.Name.LocalName == "Match" && MatchTargets(e, EndEventAttributeId, ResourceCategory))
                .ToList();
            if (scoped.Count > 0)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "policy.checkEndEvents",
                        "Could not read config/process/process.bpmn, so end-event-scoped grants in policy.xml "
                            + "could not be verified against the process and were not counted when checking the "
                            + "app owner's rights.",
                        [
                            UpgradeEvidence.File(AppPaths.Process),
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

        var missing = requiredActions
            .Where(action => !IsActionGrantedToOrg(root, org, app, action, endEventIds))
            .ToList();
        if (missing.Count > 0)
        {
            var edit = PolicyRuleInsertion.Propose(
                text,
                root,
                1,
                layout =>
                    BuildRuleXml(layout.Prefix, layout.RuleIds[0], org, app, missing, indent: "  ", layout.Newline)
            );
            if (edit is PolicyEdit.Proposed proposed)
            {
                replacement = AppFile.ReplaceText(policyFile.Path, text, proposed.Text, hadBom);
                findings.Add(
                    UpgradeFinding.Warning(
                        "policy.addedOwnerGrant",
                        $"Added a policy rule granting the app owner '{org}' the action(s) "
                            + $"[{string.Join(", ", missing)}] on {org}/{app} in any process state. "
                            + "The v9 workflow engine reads and writes the instance as the service owner while it moves "
                            + "the process on, so these rights are required for the process to advance. Please review "
                            + "the new rule.",
                        [UpgradeEvidence.File(AppPaths.Policy, symbol: "Rule")]
                    )
                );
            }
            else if (edit is PolicyEdit.Refused refused)
            {
                var site = UpgradeEvidence.File(AppPaths.Policy, refused.Line, "Rule");
                findings.Add(UpgradeFinding.Warning("policy.addOwnerGrant", GrantFailure(missing, refused), [site]));
                findings.Add(
                    UpgradeFinding.Manual(
                        "policy.addOwnerGrant",
                        "Grant is still missing and must be added by hand. See warning above.",
                        [site]
                    )
                );
            }
        }
        return new MigrationResult(findings, replacement is null ? [] : [replacement]);
    }

    private static string GrantFailure(IReadOnlyList<string> actions, PolicyEdit.Refused failure) =>
        failure.Reason switch
        {
            PolicyEditFailure.NoInsertionPoint =>
                "Could not find an insertion point in policy.xml. Please grant the app owner the action(s) "
                    + $"[{string.Join(", ", actions)}] manually.",
            PolicyEditFailure.InvalidXml =>
                $"Inserting the service-owner rule into {AppPath.Parse(AppPaths.Policy).FileName} would produce invalid XML "
                    + $"({failure.Diagnostic}). Left the file unchanged - please grant the app owner the action(s) "
                    + $"[{string.Join(", ", actions)}] manually.",
            PolicyEditFailure.MissingInsertedRule =>
                $"Could not insert the service-owner rule into {AppPath.Parse(AppPaths.Policy).FileName} safely (the "
                    + "insertion point appears to be inside a comment or other non-element content). Left the "
                    + $"file unchanged - please grant the app owner the action(s) [{string.Join(", ", actions)}] "
                    + "manually.",
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

    /// <summary>
    /// Determines the org/app values to check grants for and to use in the inserted rule.
    /// Studio-generated policies use the <c>[ORG]</c>/<c>[APP]</c> template placeholders (substituted
    /// at deploy time); when the policy uses them anywhere, so do we. Otherwise the authoritative
    /// source is applicationmetadata.json - a policy can legally mention other orgs (e.g. a cross-org
    /// data-access rule), so scanning the policy for "the" org risks picking the wrong one. Only when
    /// neither is available do we fall back to the first value the policy uses, then the placeholders.
    /// </summary>
    private async Task<(string Org, string App, ValueList<string> Actions)> ResolveGrant(
        XElement root,
        CancellationToken token
    )
    {
        // Read unconditionally: the metadata also tells us whether the app deletes its instances at
        // process end, which the placeholder shortcut below would otherwise skip.
        var (metadataOrg, metadataApp, autoDelete) = await GetOrgAndAppFromApplicationMetadata(token);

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

        return (org, app, autoDelete ? [.. _requiredActions, "delete"] : _requiredActions);
    }

    private async Task<(string? Org, string? App, bool AutoDelete)> GetOrgAndAppFromApplicationMetadata(
        CancellationToken token
    )
    {
        var metadataFile = await _app.Read(_app.InApp(AppPaths.ProjectRelative(AppPaths.Metadata)), token);
        if (metadataFile is null)
            return (null, null, false);

        try
        {
            using var reader = new StreamReader(new MemoryStream(metadataFile.Bytes.ToArray(), writable: false));
            using var doc = JsonDocument.Parse(await reader.ReadToEndAsync(token), AppJsonOptions.Document);
            var org = doc.RootElement.TryGetProperty("org", out var orgProp) ? orgProp.GetString() : null;

            // An app that deletes its own instances at process end does so as the service owner, so
            // the org needs 'delete' too.
            var autoDelete =
                doc.RootElement.TryGetProperty("autoDeleteOnProcessEnd", out var autoDeleteProp)
                && autoDeleteProp.ValueKind == JsonValueKind.True;

            // "id" is "org/app"; it is also the org fallback when the dedicated field is missing.
            string? app = null;
            if (
                doc.RootElement.TryGetProperty("id", out var idProp)
                && idProp.GetString() is { } id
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
    /// Checks whether some Permit rule grants <paramref name="action"/> to the org subject for this
    /// app's resources, by evaluating each rule's Target with proper XACML semantics against a
    /// simulated engine request (AND over AnyOf, OR over AllOf, AND over Match). Rules scoped to a
    /// specific task (<c>urn:altinn:task</c>) never count: the engine needs every required action
    /// in any process state. End-event scoping counts for <c>complete</c> when the Match names an end event that actually
    /// exists in the process (<paramref name="endEventIds"/>), since that action is only used at end
    /// events (this is how the standard template grants it).
    /// </summary>
    private static bool IsActionGrantedToOrg(
        XElement root,
        string orgValue,
        string appValue,
        string action,
        IReadOnlySet<string>? endEventIds
    )
    {
        foreach (var rule in root.Elements().Where(e => e.Name.LocalName == "Rule"))
        {
            if (!string.Equals(rule.Attribute("Effect")?.Value, "Permit", StringComparison.OrdinalIgnoreCase))
                continue;

            // A Condition narrows the rule in ways we cannot evaluate statically.
            if (rule.Elements().Any(e => e.Name.LocalName == "Condition"))
                continue;

            var target = rule.Elements().FirstOrDefault(e => e.Name.LocalName == "Target");

            // Per XACML, a missing/empty Target applies to any request.
            bool applies =
                target is null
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
                                    .All(m => MatchSatisfied(m, orgValue, appValue, action, endEventIds))
                            )
                    );

            if (applies)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a single Match is satisfied by the simulated engine request: the org as subject,
    /// this app as the resource, and <paramref name="action"/> as the action. Matches on attributes
    /// the request does not carry (roles, party types, custom attributes, ...) are unsatisfied, so a
    /// rule constrained by them is conservatively not counted as a grant.
    /// </summary>
    private static bool MatchSatisfied(
        XElement match,
        string orgValue,
        string appValue,
        string action,
        IReadOnlySet<string>? endEventIds
    )
    {
        var designator = match.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeDesignator");
        var attributeId = designator?.Attribute("AttributeId")?.Value;
        var category = designator?.Attribute("Category")?.Value;
        if (attributeId is null || category is null)
            return false;

        bool ValueIs(string expected) => string.Equals(MatchValue(match), expected, StringComparison.OrdinalIgnoreCase);

        return (category, attributeId) switch
        {
            (SubjectCategory, OrgAttributeId) => ValueIs(orgValue),
            (ResourceCategory, OrgAttributeId) => ValueIs(orgValue),
            (ResourceCategory, AppAttributeId) => ValueIs(appValue),
            (ActionCategory, ActionAttributeId) => ValueIs(action),
            // 'complete' only happens at an end event, so end-event scoping does not narrow it -
            // but only when the Match names an end event the process actually has.
            (ResourceCategory, EndEventAttributeId) => string.Equals(
                action,
                "complete",
                StringComparison.OrdinalIgnoreCase
            )
                && endEventIds is not null
                && MatchValue(match) is { } endEventId
                && endEventIds.Contains(endEventId),
            _ => false,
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
        string org,
        string app,
        IReadOnlyList<string> actions,
        string indent,
        string newline
    )
    {
        const string stringDataType = "http://www.w3.org/2001/XMLSchema#string";
        const string equal = "urn:oasis:names:tc:xacml:1.0:function:string-equal";
        const string equalIgnoreCase = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";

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
            Line(depth + 1, $"<{p}AttributeValue DataType=\"{stringDataType}\">{value}</{p}AttributeValue>");
            Line(
                depth + 1,
                $"<{p}AttributeDesignator AttributeId=\"{attributeId}\" Category=\"{category}\" "
                    + $"DataType=\"{stringDataType}\" MustBePresent=\"false\"/>"
            );
            Line(depth, $"</{p}Match>");
        }

        Line(1, $"<{p}Rule RuleId=\"{ruleId}\" Effect=\"Permit\">");
        Line(
            2,
            $"<{p}Description>Rule added by the v8 to v9 upgrade: gives the app owner {org} the right to "
                + $"{string.Join(", ", actions)} instances of {org}/{app} in any process state. The v9 workflow "
                + "engine persists process-state transitions to Storage out-of-band as the service owner rather "
                + $"than in-app as the current user.</{p}Description>"
        );
        Line(2, $"<{p}Target>");

        Line(3, $"<{p}AnyOf>");
        Line(4, $"<{p}AllOf>");
        Match(5, equalIgnoreCase, org, OrgAttributeId, SubjectCategory);
        Line(4, $"</{p}AllOf>");
        Line(3, $"</{p}AnyOf>");

        Line(3, $"<{p}AnyOf>");
        Line(4, $"<{p}AllOf>");
        Match(5, equal, org, OrgAttributeId, ResourceCategory);
        Match(5, equal, app, AppAttributeId, ResourceCategory);
        Line(4, $"</{p}AllOf>");
        Line(3, $"</{p}AnyOf>");

        Line(3, $"<{p}AnyOf>");
        foreach (var action in actions)
        {
            Line(4, $"<{p}AllOf>");
            Match(5, equalIgnoreCase, action, ActionAttributeId, ActionCategory);
            Line(4, $"</{p}AllOf>");
        }
        Line(3, $"</{p}AnyOf>");

        Line(2, $"</{p}Target>");
        sb.Append(indent).Append("</").Append(p).Append("Rule>");

        return sb.ToString();
    }

    /// <summary>
    /// Loads the facts about the process that the grant evaluation needs: the end-event ids, to
    /// verify end-event-scoped 'complete' grants against real end events. Returns null when the
    /// process file is missing or unreadable.
    /// </summary>
    private IReadOnlySet<string>? EndEventIds()
    {
        var processFile = _app.Read(_app.InApp(AppPaths.ProjectRelative(AppPaths.Process)));
        if (processFile is null || !processFile.TryDecodeUtf8(out var decoded))
            return null;

        XDocument processDoc;
        try
        {
            processDoc = XDocument.Parse(decoded.Text);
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
