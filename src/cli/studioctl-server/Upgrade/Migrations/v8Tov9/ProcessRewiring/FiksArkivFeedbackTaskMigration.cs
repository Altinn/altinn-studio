using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessAdvisories;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessRewiring;

/// <summary>
/// Removes the feedback task v8 apps put after a Fiks Arkiv task to wait for the receipt, which in v9 would hold every
/// instance for good: the v9 Fiks Arkiv task waits for the receipt itself and ends with its error action, by default
/// <c>reject</c>, when the archiving fails.
///
/// The shape removed is the one Altinn Studio's Fiks Arkiv template made: the Fiks Arkiv task, optionally a gateway
/// with a <c>reject</c> branch and one other, the feedback task on the other branch, and after it either the next
/// element or a second such gateway. The second gateway goes too, when its <c>reject</c> branch leads where the first
/// one's does, so a failed receipt still ends up there. The branch that led to the feedback task then leads to what
/// followed it. Any other shape, or a feedback task that data types, settings, policy rules, a UI folder or code refer to,
/// is left for the feedback task advisory to report. So is one between gateways when the app's errorHandling.action is
/// not <c>reject</c>, or code may set the Fiks Arkiv configuration: the gateways route on <c>reject</c>, and a failed
/// archiving would take their other branch.
/// </summary>
internal static partial class FiksArkivFeedbackTaskMigration
{
    public static MigrationResult Plan(string projectFolder)
    {
        var findings = new List<UpgradeFinding>();
        var (process, problem) = ProcessXml.Load(projectFolder);
        if (process is null)
        {
            if (problem is not null)
                findings.Add(
                    UpgradeFinding.Manual(
                        "process.fiksArkivFeedbackTask.manual",
                        $"{problem}; skipped removing feedback tasks after Fiks Arkiv tasks.",
                        [new UpgradeEvidence(AppPaths.Process)]
                    )
                );
            return new MigrationResult(findings: findings);
        }

        var removed = new List<string>();
        var removedTasks = new List<string>();
        var (section, configuredInCode) = FiksArkivConfiguration(process.AppFolder);
        var errorAction = OtherErrorAction(process.AppFolder, section);
        var fiksTaskIds = process
            .ServiceTasks()
            .Where(t => ProcessXml.TaskType(t) == "fiksArkiv")
            .Select(ProcessXml.Id)
            .ToList();
        foreach (var fiksTaskId in fiksTaskIds)
        {
            if (
                process.ById(fiksTaskId) is not { } fiksTask
                || FindRemoval(process, fiksTask) is not { } removal
                || IsReferenced(process, removal.Feedback)
                || process.IsReferencedBesideFlows(removal.Removed)
            )
                continue;

            if (errorAction is { } action && removal.Into.Attribute("sourceRef")?.Value != fiksTaskId)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "process.fiksArkivFeedbackTask.manual",
                        $"Left the feedback task '{ProcessXml.Id(removal.Feedback)}' after the Fiks Arkiv service task "
                            + $"'{fiksTaskId}' in {ProcessXml.ProcessPath}: errorHandling.action in {action.File} is "
                            + $"'{action.Value}', and the gateways around the feedback task route on 'reject'. In v9 the "
                            + $"Fiks Arkiv task ends with '{action.Value}' when the archiving fails. Route that action "
                            + "where a failed archiving should go, and remove the feedback task.",
                        [new UpgradeEvidence(AppPaths.Process)]
                    )
                );
                continue;
            }

            if (configuredInCode is not null && removal.Into.Attribute("sourceRef")?.Value != fiksTaskId)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "process.fiksArkivFeedbackTask.manual",
                        $"Left the feedback task '{ProcessXml.Id(removal.Feedback)}' after the Fiks Arkiv service task "
                            + $"'{fiksTaskId}' in {ProcessXml.ProcessPath}: {configuredInCode} sets the Fiks Arkiv "
                            + "configuration in code, so its errorHandling.action may not be 'reject', and the gateways "
                            + "around the feedback task route on 'reject'. In v9 the Fiks Arkiv task ends with that action "
                            + "when the archiving fails. Route it where a failed archiving should go, and remove the "
                            + "feedback task.",
                        [new UpgradeEvidence(AppPaths.Process)]
                    )
                );
                continue;
            }

            removedTasks.Add($"'{ProcessXml.Id(removal.Feedback)}'");
            var description = Apply(process, fiksTask, removal);
            var (next, saveProblem) = process.Commit();
            if (next is null)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "process.fiksArkivFeedbackTask.manual",
                        $"{saveProblem}; left it unchanged, so the feedback tasks {string.Join(", ", removedTasks)} "
                            + "after Fiks Arkiv tasks are still in it.",
                        [new UpgradeEvidence(AppPaths.Process)]
                    )
                );
                return new MigrationResult(findings: findings);
            }
            process = next;
            removed.Add(description);
        }

        if (removed.Count == 0)
            return new MigrationResult(findings: findings);

        var edit = process.PlanEdit();
        foreach (var removal in removed)
            findings.Add(
                UpgradeFinding.Warning(
                    "process.fiksArkivFeedbackTask.removed",
                    removal,
                    [new UpgradeEvidence(AppPaths.Process)]
                )
            );
        return new MigrationResult(findings: findings, edits: [edit]);
    }

    /// <param name="Into">The flow that leads to the feedback task, from the Fiks Arkiv task or the gateway after it.</param>
    /// <param name="Feedback">The feedback task.</param>
    /// <param name="Continuation">The flow whose target <paramref name="Into"/> will lead to.</param>
    /// <param name="Removed">The elements to remove, the feedback task among them.</param>
    /// <param name="DroppedReject">The second gateway's reject branch, if it has one.</param>
    private sealed record Removal(
        XElement Into,
        XElement Feedback,
        XElement Continuation,
        XElement[] Removed,
        XElement? DroppedReject
    );

    private static Removal? FindRemoval(ProcessXml process, XElement fiksTask)
    {
        if (process.Outgoing(fiksTask) is not [var into])
            return null;

        XElement? reject = null;
        var next = process.Target(into);
        if (ProcessXml.IsExclusiveGateway(next))
        {
            if (RejectSplit(process, next, into) is not { } split)
                return null;
            (reject, into) = split;
            next = process.Target(into);
        }

        if (next is not { Name.LocalName: "task" } feedback || ProcessXml.TaskType(feedback) != "feedback")
            return null;
        if (process.Incoming(feedback) is not [var onlyInto] || onlyInto != into)
            return null;
        if (process.Outgoing(feedback) is not [var leaving] || process.Target(leaving) is not { } after)
            return null;
        if (!ProcessXml.IsGateway(after))
            return new Removal(into, feedback, leaving, [feedback, leaving], null);

        if (
            reject is null
            || !ProcessXml.IsExclusiveGateway(after)
            || Branches(process, after) is not ({ } secondReject, { } secondOther)
            || secondReject.Attribute("targetRef")?.Value != reject.Attribute("targetRef")?.Value
        )
            return null;

        // Another branch leads to the second gateway too, so it stays, and the first gateway leads to it. v9 passes
        // the Fiks Arkiv task's action on through both, and the first one has already taken a 'reject'.
        if (process.Incoming(after) is not [var onlyLeaving] || onlyLeaving != leaving)
            return new Removal(into, feedback, leaving, [feedback, leaving], null);

        if (process.Target(secondOther) is not { } continuation || ProcessXml.IsGateway(continuation))
            return null;

        return new Removal(
            into,
            feedback,
            secondOther,
            [feedback, leaving, after, secondReject, secondOther],
            secondReject
        );
    }

    /// <summary>
    /// The reject branch and the other branch of a gateway that <paramref name="into"/> alone leads to and that has a
    /// <c>reject</c> branch and one that is taken otherwise.
    /// </summary>
    private static (XElement Reject, XElement Other)? RejectSplit(
        ProcessXml process,
        XElement gateway,
        XElement into
    ) => process.Incoming(gateway) is [var only] && only == into ? Branches(process, gateway) : null;

    /// <summary>The reject branch and the other branch of a gateway that has a <c>reject</c> branch and one that is
    /// taken otherwise.</summary>
    private static (XElement Reject, XElement Other)? Branches(ProcessXml process, XElement gateway)
    {
        if (process.Outgoing(gateway) is not [var first, var second])
            return null;

        var (reject, other) = ProcessXml.Test(gateway, first) == ActionTest.Reject ? (first, second) : (second, first);
        if (
            ProcessXml.Test(gateway, reject) != ActionTest.Reject
            || ProcessXml.Test(gateway, other) is not (ActionTest.NotReject or ActionTest.Otherwise)
        )
            return null;
        return (reject, other);
    }

    /// <summary>
    /// Whether anything but the flows around it names the feedback task: a data type or setting, its UI folder, code, or
    /// another element of the process.
    /// </summary>
    private static bool IsReferenced(ProcessXml process, XElement feedback)
    {
        var id = ProcessXml.Id(feedback) ?? "";
        var appFolder = process.AppFolder;

        if (Directory.Exists(Path.Combine(appFolder, "ui", id)))
            return true;

        var otherElements = process
            .Process.Descendants()
            .Where(e =>
                !e.HasElements
                && e.Name.LocalName is not ("incoming" or "outgoing")
                && !e.AncestorsAndSelf().Contains(feedback)
            );
        if (otherElements.Any(e => e.Value.Trim() == id))
            return true;

        var policies = Path.Combine(appFolder, "config", "authorization");
        if (
            Directory.Exists(policies)
            && Directory
                .EnumerateFiles(policies, "*.xml", SearchOption.AllDirectories)
                .Any(file => NamesInPolicy(file, id))
        )
            return true;

        var quoted = $"\"{id}\"";
        return Directory
            .EnumerateFiles(appFolder, "*", SearchOption.AllDirectories)
            .Where(file =>
                Path.GetExtension(file) is ".cs" or ".json"
                && !Path.GetRelativePath(appFolder, file)
                    .Split(Path.DirectorySeparatorChar)
                    .Any(part => part is "bin" or "obj")
            )
            .Any(file =>
                File.ReadAllText(file) is var text
                && (
                    text.Contains(quoted, StringComparison.Ordinal)
                    || (Path.GetExtension(file) == ".json" && HasString(text, id))
                )
            );
    }

    /// <summary>
    /// Whether a value in the policy is the id, however the XML escapes it, as in <c>&amp;#84;ask_1</c>. A policy that
    /// does not read counts as naming it, so the task is left for the developer.
    /// </summary>
    private static bool NamesInPolicy(string file, string id)
    {
        try
        {
            return XDocument
                .Load(file)
                .Descendants()
                .Any(e => !e.HasElements && e.Value.Trim() == id || e.Attributes().Any(a => a.Value.Trim() == id));
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Whether the JSON has the string, however it is escaped, as in <c>"\u0054ask_1"</c>.</summary>
    private static bool HasString(string json, string value)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
            );
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
            return Strings(document.RootElement).Contains(value);

        static IEnumerable<string?> Strings(JsonElement element) =>
            element.ValueKind switch
            {
                JsonValueKind.String => [element.GetString()],
                JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
                JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value)),
                _ => [],
            };
    }

    /// <summary>
    /// The errorHandling.action an appsettings file sets, when it is not <c>reject</c>. The Fiks Arkiv task ends with
    /// it when the archiving fails.
    /// </summary>
    private static (string File, string Value)? OtherErrorAction(string appFolder, string section)
    {
        var options = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        foreach (var file in Directory.EnumerateFiles(appFolder, "appsettings*.json", SearchOption.TopDirectoryOnly))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllText(file), options);
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                if (FiksArkivErrorAction(document.RootElement, section) is { } action && action != "reject")
                    return (Path.GetFileName(file), action);
            }
        }

        return null;
    }

    /// <summary>
    /// The configuration section the Fiks Arkiv task reads: <c>FiksArkivSettings</c>, or the one the app names with
    /// <c>WithFiksArkivConfig("...")</c>. And a C# file that sets the configuration in code, where the error action the
    /// task ends with may differ from appsettings: one that passes <c>WithFiksArkivConfig</c> anything but a section
    /// name, configures <c>FiksArkivSettings</c> options, or names more than one section.
    /// </summary>
    private static (string Section, string? ConfiguredInCode) FiksArkivConfiguration(string appFolder)
    {
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? configuredInCode = null;
        foreach (
            var file in Directory
                .EnumerateFiles(appFolder, "*.cs", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(appFolder, file))
                .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                .Order(StringComparer.Ordinal)
        )
        {
            var text = File.ReadAllText(Path.Combine(appFolder, file));
            foreach (Match match in FiksArkivSection().Matches(text))
                sections.Add(match.Groups["section"].Value);
            if (configuredInCode is null && ConfiguresFiksArkiv().IsMatch(text))
                configuredInCode = file.Replace(Path.DirectorySeparatorChar, '/');
        }

        return sections.Count switch
        {
            0 => ("FiksArkivSettings", configuredInCode),
            1 => (sections.Single(), configuredInCode),
            _ => ("FiksArkivSettings", configuredInCode ?? "The app's code"),
        };
    }

    [GeneratedRegex(
        @"\bWithFiksArkivConfig\s*\(\s*""(?<section>[^""\\]+)""\s*\)",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex FiksArkivSection();

    [GeneratedRegex(
        @"\bWithFiksArkivConfig\b(?!\s*\(\s*""[^""\\]+""\s*\))|\b(?:Configure|PostConfigure|ConfigureAll|PostConfigureAll|AddOptions)\s*<\s*(?:[\w.]+\.)?FiksArkivSettings\s*>",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex ConfiguresFiksArkiv();

    /// <summary>
    /// The errorHandling.action in the section the Fiks Arkiv task reads. Without one there, any other
    /// errorHandling.action than <c>reject</c>, as the app may read Fiks Arkiv's settings from another section.
    /// </summary>
    private static string? FiksArkivErrorAction(JsonElement root, string section)
    {
        var path = section.Split(':');
        var actions = ErrorActions(root, []).ToList();
        if (
            actions.FirstOrDefault(a =>
                a.Path.Count > path.Length
                && a.Path.Take(path.Length).SequenceEqual(path, StringComparer.OrdinalIgnoreCase)
            ) is
            { Value: { } bound }
        )
            return bound;
        return actions.Select(a => a.Value).FirstOrDefault(a => a != "reject");
    }

    private static IEnumerable<(List<string> Path, string Value)> ErrorActions(JsonElement element, List<string> path)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().SelectMany(item => ErrorActions(item, path));
        if (element.ValueKind != JsonValueKind.Object)
            return [];

        return element
            .EnumerateObject()
            .SelectMany(property =>
            {
                var here = path.Append(property.Name).ToList();
                if (
                    property.Name.Equals("errorHandling", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.Object
                    && property
                        .Value.EnumerateObject()
                        .FirstOrDefault(p => p.Name.Equals("action", StringComparison.OrdinalIgnoreCase))
                        is { Value.ValueKind: JsonValueKind.String } action
                    && action.Value.GetString() is { } value
                    && !string.IsNullOrWhiteSpace(value)
                )
                    return [(here, value)];
                return ErrorActions(property.Value, here);
            });
    }

    private static string Apply(ProcessXml process, XElement fiksTask, Removal removal)
    {
        var feedbackId = ProcessXml.Id(removal.Feedback);
        var leadingFrom = removal.Into.Attribute("sourceRef")?.Value;
        var next = removal.Continuation.Attribute("targetRef")?.Value;
        var secondGateway = removal.DroppedReject?.Attribute("sourceRef")?.Value;

        if (removal.DroppedReject is { } dropped)
            process.Unlist(process.Target(dropped), "incoming", ProcessXml.Id(dropped));
        process.Retarget(removal.Into, removal.Continuation);
        process.Remove(removal.Removed);

        var also = secondGateway is null ? "" : $", and the gateway '{secondGateway}' after it,";
        return $"Removed the feedback task '{feedbackId}'{also} after the Fiks Arkiv service task "
            + $"'{ProcessXml.Id(fiksTask)}' in {ProcessXml.ProcessPath}; '{leadingFrom}' now leads straight to "
            + $"'{next}'. In v8 the feedback task held the instance until the receipt arrived. In v9 the Fiks Arkiv "
            + "task waits for the receipt itself and ends with its error action when the archiving fails, and "
            + "nothing would move an instance on from the feedback task. Deploy the first v9 version at a quiet time, "
            + "when no instance is waiting in the feedback task: v9 cannot move those on. "
            + FeedbackAfterServiceTaskAdvisor.WaitingInstancesQuery(feedbackId ?? "");
    }
}
