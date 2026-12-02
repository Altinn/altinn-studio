using Altinn.App.Analyzers.Process;
using Altinn.App.Analyzers.Utils;
using NanoJsonReader;

namespace Altinn.App.Analyzers.Authorization;

/// <summary>
/// Checks that the app's XACML policy permits the app owner (org) everything the app does as the
/// service owner. See <see cref="ServiceOwnerActions"/> for what that is and why.
/// </summary>
internal static class ServiceOwnerPolicyUtils
{
    private const string PolicyPath = "config/authorization/policy.xml";

    private const string InconclusiveRule =
        "the policy grants it only through a rule this analysis cannot decide statically (a condition, "
        + "a grant scoped to a single task, or an attribute or match function it does not model)";

    private const string InconclusivePolicyTarget =
        "the <Target> of the <Policy> element limits which requests the policy applies to in a way this "
        + "analysis cannot decide statically (a single task, or an attribute or match function it does not model)";

    // The two remedies end the ALTINNAPP0800 message, whose format adds the full stop.
    private const string GrantInRule =
        "Grant the action(s) to the org subject in config/authorization/policy.xml, or run the v8 to v9 "
        + "upgrade to have a rule inserted";

    private const string WidenPolicyTarget =
        "The <Target> of the <Policy> element does not apply to that request, and a rule only applies within "
        + "it. Change that <Target> in config/authorization/policy.xml so that the policy applies to the app "
        + "owner's request";

    private const string EndEventsUnknown =
        "process.bpmn is missing or could not be parsed, so a grant scoped to an end event could not be checked";

    private static readonly HashSet<string> _noEndEvents = new();

    internal static bool IsPolicyFile(AdditionalText text) =>
        text.Path.Replace('\\', '/').EndsWith(PolicyPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Appends a diagnostic for every action the app owner needs but the policy does not grant
    /// (<see cref="Diagnostics.Authorization.MissingServiceOwnerGrant"/>), or one warning when the
    /// policy cannot be evaluated at all
    /// (<see cref="Diagnostics.Authorization.ServiceOwnerGrantNotVerifiable"/>).
    /// </summary>
    /// <param name="policyFile">config/authorization/policy.xml, or null when the app has none.</param>
    /// <param name="processFile">config/process/process.bpmn, or null when the app has none.</param>
    /// <param name="metadataFile">config/applicationmetadata.json, or null when the app has none.</param>
    /// <param name="token">Cancellation for the file reads.</param>
    /// <param name="diagnostics">Collects the diagnostics to report.</param>
    internal static void CollectPolicyDiagnostics(
        AdditionalText? policyFile,
        AdditionalText? processFile,
        AdditionalText? metadataFile,
        CancellationToken token,
        List<Diagnostic> diagnostics
    )
    {
        var (metadataOrg, metadataApp, autoDeleteOnProcessEnd, confirmOnProcessEnd) = ReadMetadata(metadataFile, token);

        var endEventIds = processFile is null ? null : ReadEndEventIds(processFile, token);
        var requirements = BuildRequirements(autoDeleteOnProcessEnd, confirmOnProcessEnd);

        if (policyFile is null)
        {
            // Nothing to anchor a location to, and nothing to evaluate.
            return;
        }

        var policyContent = policyFile.GetText(token)?.ToString();
        var policy = policyContent is null ? null : XacmlPolicy.TryParse(policyContent);
        if (policy is null || policyContent is null)
        {
            var (fallbackOrg, fallbackApp) = (
                metadataOrg ?? XacmlPolicy.OrgPlaceholder,
                metadataApp ?? XacmlPolicy.AppPlaceholder
            );
            diagnostics.Add(
                NotVerifiable(
                    FileLocationHelper.GetLocation(policyFile, 0, null),
                    fallbackOrg,
                    fallbackApp,
                    AllActions(requirements),
                    "policy.xml could not be read as an XACML policy document"
                )
            );
            return;
        }

        var (org, app) = policy.ResolveOrgAndApp(metadataOrg, metadataApp);
        var location = PolicyLocation(policyFile, policyContent, policy);

        if (policy.HasDenyRules)
        {
            // With a deny-overrides combining algorithm a Permit found here can still be overridden,
            // so no per-action verdict is trustworthy.
            diagnostics.Add(
                NotVerifiable(
                    location,
                    org,
                    app,
                    AllActions(requirements),
                    "policy.xml contains Deny rules, whose effect on the app owner this analysis cannot evaluate"
                )
            );
            return;
        }

        foreach (var requirement in requirements)
        {
            var evaluation = policy.Evaluate(org, app, requirement.AnyOfActions, endEventIds);
            switch (evaluation.Result)
            {
                case GrantResult.Missing:
                    diagnostics.Add(
                        Diagnostic.Create(
                            Diagnostics.Authorization.MissingServiceOwnerGrant,
                            location,
                            org,
                            Format(requirement.AnyOfActions),
                            app,
                            requirement.Reason,
                            evaluation.LimitedByPolicyTarget ? WidenPolicyTarget : GrantInRule
                        )
                    );
                    break;
                case GrantResult.Inconclusive:
                    // Evaluated again with no end events, a grant scoped to one does not apply. If nothing
                    // else grants the action then, only the unreadable process left it undecided.
                    var onlyEndEventsUnknown =
                        endEventIds is null
                        && policy.Evaluate(org, app, requirement.AnyOfActions, _noEndEvents).Result
                            == GrantResult.Missing;
                    var reason =
                        onlyEndEventsUnknown ? EndEventsUnknown
                        : evaluation.LimitedByPolicyTarget ? InconclusivePolicyTarget
                        : InconclusiveRule;
                    diagnostics.Add(NotVerifiable(location, org, app, Format(requirement.AnyOfActions), reason));
                    break;
            }
        }
    }

    private static Diagnostic NotVerifiable(Location location, string org, string app, string actions, string reason) =>
        Diagnostic.Create(
            Diagnostics.Authorization.ServiceOwnerGrantNotVerifiable,
            location,
            org,
            actions,
            app,
            reason
        );

    /// <summary>
    /// The actions the app owner must hold, in a stable order: the unconditional baseline first,
    /// then the ones the app metadata adds.
    /// </summary>
    private static List<Requirement> BuildRequirements(bool autoDeleteOnProcessEnd, bool confirmOnProcessEnd)
    {
        var requirements = new List<Requirement>
        {
            new(ServiceOwnerActions.Read, "reads instance data"),
            new(ServiceOwnerActions.Write, "writes instance data"),
        };

        if (confirmOnProcessEnd)
        {
            requirements.Add(
                new Requirement(
                    ServiceOwnerActions.Complete,
                    "confirms the instance as complete at process end (onProcessEnd.confirm)"
                )
            );
        }

        if (autoDeleteOnProcessEnd)
        {
            requirements.Add(
                new Requirement(
                    ServiceOwnerActions.Delete,
                    "deletes the instance at process end (autoDeleteOnProcessEnd)"
                )
            );
        }

        return requirements;
    }

    private static string AllActions(List<Requirement> requirements) =>
        Format(requirements.SelectMany(r => r.AnyOfActions).Distinct(StringComparer.Ordinal).ToList());

    private static string Format(IReadOnlyList<string> actions) => string.Join(", ", actions);

    private static (string? Org, string? App, bool AutoDeleteOnProcessEnd, bool ConfirmOnProcessEnd) ReadMetadata(
        AdditionalText? metadataFile,
        CancellationToken token
    )
    {
        var content = metadataFile?.GetText(token)?.ToString();
        if (content is null)
        {
            return (null, null, false, false);
        }

        try
        {
            var metadata = JsonValue.Parse(content);
            if (metadata.Type != JsonType.Object)
            {
                // Structural errors are reported by the FormDataWrapperAnalyzer (ALTINNAPP0002).
                return (null, null, false, false);
            }

            var orgProperty = metadata.GetProperty("org");
            var org = orgProperty?.Type == JsonType.String ? orgProperty.GetString() : null;

            // "id" is "org/app", and also the fallback when the dedicated org field is missing.
            string? app = null;
            var idProperty = metadata.GetProperty("id");
            if (idProperty?.Type == JsonType.String && idProperty.GetString() is { } id)
            {
                var separator = id.IndexOf('/');
                if (separator > 0 && separator < id.Length - 1)
                {
                    org ??= id.Substring(0, separator);
                    app = id.Substring(separator + 1);
                }
            }

            var autoDelete = metadata.GetPropertyIgnoreCase("autoDeleteOnProcessEnd");
            var onProcessEnd = metadata.GetPropertyIgnoreCase("onProcessEnd");
            var confirm = onProcessEnd?.Type == JsonType.Object ? onProcessEnd.GetPropertyIgnoreCase("confirm") : null;
            return (
                string.IsNullOrWhiteSpace(org) ? null : org,
                string.IsNullOrWhiteSpace(app) ? null : app,
                autoDelete?.Type == JsonType.Boolean && autoDelete.GetBool(),
                confirm?.Type == JsonType.Boolean && confirm.GetBool()
            );
        }
        catch (NanoJsonException)
        {
            // Malformed JSON is reported by the FormDataWrapperAnalyzer (ALTINNAPP0002).
            return (null, null, false, false);
        }
    }

    /// <summary>
    /// The ids of the process's end events, which a <c>complete</c> grant may be scoped to, or null when the
    /// process cannot be read.
    /// </summary>
    private static HashSet<string>? ReadEndEventIds(AdditionalText processFile, CancellationToken token)
    {
        if (ProcessFile.TryParse(processFile, token) is not { } parsed)
        {
            return null;
        }

        var endEventIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endEvent in parsed.Document.Descendants(ProcessFile.EndEvent))
        {
            if (endEvent.Attribute("id")?.Value is { Length: > 0 } id)
            {
                endEventIds.Add(id);
            }
        }

        return endEventIds;
    }

    /// <summary>
    /// Anchors the diagnostics on the policy's root element. The problem is an absent rule, so
    /// there is nothing narrower to point at, and the document element is where a reader starts.
    /// </summary>
    private static Location PolicyLocation(AdditionalText policyFile, string content, XacmlPolicy policy) =>
        FileLocationHelper.GetXmlElementLocation(policyFile, content, policy.RootLineInfo);

    /// <param name="AnyOfActions">The app owner needs at least one of these.</param>
    /// <param name="Reason">What the app does as the service owner, phrased to follow "the app ...".</param>
    private sealed record Requirement(IReadOnlyList<string> AnyOfActions, string Reason);
}
