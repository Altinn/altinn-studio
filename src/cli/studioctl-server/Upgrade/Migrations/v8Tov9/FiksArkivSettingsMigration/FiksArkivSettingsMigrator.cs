using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.FiksArkivSettingsMigration;

/// <summary>
/// Removes the <c>moveToNextTask</c> setting from the Fiks Arkiv <c>successHandling</c> and
/// <c>errorHandling</c> blocks in the app's appsettings files, and says what changes where it was
/// <c>false</c>. A concluded Fiks Arkiv task in v9 always moves the process on: with the success action
/// once the archive confirms the record, and with the error action (<c>reject</c> by default) when the
/// archiving cannot succeed. The setting is gone from the v9 configuration model, so left in place the
/// configuration binder would ignore it silently, and an app that relied on <c>false</c> (stay put after a
/// receipt; fail the task on a rejection) has behavior to re-plan.
///
/// Also removes <c>successHandling.markInstanceComplete</c>, which v9 does not have either: a v9 app
/// confirms instances only through <c>onProcessEnd.confirm</c>, which <see cref="OnProcessEndConfirmMigration"/>
/// sets from this setting in the step before.
///
/// Also points out a Fiks Arkiv task that is not followed by an exclusive gateway: the v9 app refuses to
/// start until one separates a confirmed archiving from a rejected one. Advisory only, since adding a
/// gateway means deciding where a rejected case should go.
/// </summary>
internal sealed class FiksArkivSettingsMigrator
{
    private const string MoveToNextTask = "MoveToNextTask";
    private const string MarkInstanceComplete = "MarkInstanceComplete";
    private static readonly string[] _settingNames = [MoveToNextTask, MarkInstanceComplete];
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    private readonly string _projectFolder;

    public FiksArkivSettingsMigrator(string projectFolder)
    {
        _projectFolder = projectFolder;
    }

    /// <summary>
    /// Runs the migration. Warnings describe what was removed; a to-do means the app's behavior changes in
    /// v9 or its process needs work before the app starts. No findings means there was nothing to do.
    /// </summary>
    public async Task<MigrationResult> Plan()
    {
        var findings = new List<UpgradeFinding>();
        var edits = new List<WorkspaceEdit>();

        foreach (var file in EnumerateAppSettingsFiles(Path.Combine(_projectFolder, AppPaths.App)))
        {
            await StripRemovedSettings(file, findings, edits);
        }

        AdviseOnProcessShape(findings);

        return new MigrationResult(findings, edits);
    }

    /// <summary>
    /// Removes every whole-line <c>"moveToNextTask": true/false</c> property that sits directly inside a
    /// <c>successHandling</c> or <c>errorHandling</c> object, and every <c>"markInstanceComplete"</c> one
    /// directly inside a <c>successHandling</c> object, preserving the surrounding formatting (the same
    /// approach as the eFormidling and enablePdfCreation migrations). The parent is tracked by following the
    /// braces, so a same-named property elsewhere in the file is left alone. A property with unexpected
    /// formatting is left in place with a to-do. Verifies the result still parses before writing it.
    /// </summary>
    private static async Task StripRemovedSettings(
        string file,
        List<UpgradeFinding> findings,
        List<WorkspaceEdit> edits
    )
    {
        if (!TextContent.TryDecode(await File.ReadAllBytesAsync(file), out var decoded))
            throw new InvalidDataException($"Save {file} as UTF-8 before upgrading.");
        var original = decoded.Value;
        var hadBom = decoded.HasBom;
        if (!_settingNames.Any(name => original.Contains(name, StringComparison.OrdinalIgnoreCase)))
            return;

        var fileName = Path.GetFileName(file);
        var lines = original.Split('\n');
        var kept = new List<string>(lines.Length);
        var owners = new Stack<string?>();
        var inBlockComment = false;
        var removed = new List<(string Handler, string Setting, bool Enabled, int Line)>();

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var owner = owners.Count > 0 ? owners.Peek() : null;

            if (!inBlockComment && TryParseSettingLine(line, out var setting, out var value))
            {
                if (owner is { } handler && Holds(handler, setting))
                {
                    removed.Add((handler, setting, value, i + 1));
                    // Removing the last property of the object leaves a dangling comma on the previous one.
                    if (NextMeaningfulLine(lines, i).StartsWith('}') && kept.Count > 0)
                    {
                        var prev = kept[^1];
                        var content = prev.TrimEnd();
                        if (content.EndsWith(','))
                            kept[^1] = content[..^1] + prev[content.Length..];
                    }
                    continue;
                }
            }
            else if (
                !inBlockComment
                && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && _settingNames.FirstOrDefault(name =>
                    line.Contains($"\"{name}\"", StringComparison.OrdinalIgnoreCase)
                )
                    is { } unparsed
            )
            {
                var lineNumber = i + 1;
                findings.Add(
                    UpgradeFinding.Manual(
                        "fiksArkiv.removeInlineSetting",
                        $"Found {unparsed} on a line with unexpected formatting in {fileName} (line {lineNumber}); left "
                            + "it in place. Remove it manually: the setting no longer exists in v9"
                            + (
                                unparsed == MoveToNextTask
                                    ? ", and a Fiks Arkiv task always moves the process on when it concludes."
                                    : ", and the app confirms instances only through onProcessEnd.confirm in "
                                        + "applicationmetadata.json."
                            ),
                        [UpgradeEvidence.InApp(fileName, lineNumber, unparsed)]
                    )
                );
            }

            TrackOwners(line, owners, ref inBlockComment);
            kept.Add(line);
        }

        if (removed.Count == 0)
            return;

        var result = string.Join('\n', kept);
        try
        {
            using var _ = JsonDocument.Parse(result, AppJsonOptions.Document);
        }
        catch (JsonException ex)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "fiksArkiv.invalidRemoval",
                    $"Removing {string.Join(" and ", removed.Select(r => r.Setting).Distinct())} from {fileName} would "
                        + $"produce invalid JSON ({ex.Message}). Left the file unchanged; remove the settings manually, they "
                        + "no longer exist in v9.",
                    [
                        .. removed.Select(flag =>
                            UpgradeEvidence.InApp(fileName, flag.Line, $"{flag.Handler}:{flag.Setting}")
                        ),
                    ]
                )
            );
            return;
        }

        edits.Add(AppFile.ReplaceText(file, original, result, hadBom));
        foreach (var flag in removed)
            findings.Add(ReviewRemoval(fileName, flag.Handler, flag.Setting, flag.Enabled, flag.Line));
    }

    // Once the obsolete flag is gone the process alone cannot reveal its v8 behavior.
    // Keep those decisions separate from a missing gateway that a later run can still see.
    private static UpgradeFinding ReviewRemoval(string file, string handler, string setting, bool enabled, int line)
    {
        var site = UpgradeEvidence.InApp(file, line, $"{handler}:{setting}");
        if (setting == MarkInstanceComplete)
        {
            var message = enabled
                ? $"Removed {handler}:{setting} (true) from {file}. The v9 Fiks Arkiv task never "
                    + "confirms the instance; the app confirms it when the process ends with onProcessEnd.confirm in "
                    + "applicationmetadata.json, which the 'Confirmation at process end' step sets for an app with a "
                    + "Fiks Arkiv task."
                : $"Removed {handler}:{setting} (false) from {file}. The setting no longer exists in "
                    + "v9 and the v9 Fiks Arkiv task never confirms the instance, so the behavior is unchanged.";
            return UpgradeFinding.Warning("fiksArkiv.removedConfirmation", message, [site]);
        }
        if (enabled)
        {
            return UpgradeFinding.Warning(
                "fiksArkiv.removedAutomaticTransition",
                $"Removed {handler}:{setting} (true) from {file}. A Fiks Arkiv task in v9 always moves the "
                    + "process on when it concludes, so the setting no longer exists and the behavior is unchanged.",
                [site]
            );
        }

        var success = handler.Equals("SuccessHandling", StringComparison.OrdinalIgnoreCase);
        return success
            ? UpgradeFinding.Manual(
                "fiksArkiv.reviewSuccessTransition",
                $"Removed {handler}:{setting} (false) from {file}, and the behavior changes: in v8 the "
                    + "instance stayed on the Fiks Arkiv task after the archive confirmed the record, to be moved on "
                    + "by hand. In v9 the task always moves the process on with successHandling.action once the "
                    + "receipt arrives. Review what the instance was waiting for while it stayed put, and model it as "
                    + "a task after the Fiks Arkiv task if it is still needed.",
                [site]
            )
            : UpgradeFinding.Manual(
                "fiksArkiv.reviewErrorTransition",
                $"Removed {handler}:{setting} (false) from {file}, and the behavior changes: in v8 a rejected "
                    + "archiving failed the task and left the instance for manual follow-up. In v9 the task always moves "
                    + "the process on with errorHandling.action ('reject' by default), so the process has to route that "
                    + "action: make sure an exclusive gateway follows the Fiks Arkiv task with a flow for "
                    + "[\"equals\", [\"gatewayAction\"], \"reject\"] to where someone follows the case up, and that the "
                    + "service owner has the 'reject' right in policy.xml.",
                [site]
            );
    }

    /// <summary>
    /// Advisory: a Fiks Arkiv task must be followed by an exclusive gateway in v9, or the app refuses to
    /// start. Never rewrites the process, because where a rejected case should go is the app team's call.
    /// </summary>
    private void AdviseOnProcessShape(List<UpgradeFinding> findings)
    {
        var processFile = UpgradeApp.Find(_projectFolder, AppPaths.Process);
        if (processFile is null)
            return;

        // Strict decode, same as the process rewriters: refuse non-UTF-8 rather than misread it, and strip
        // the BOM XDocument.Parse rejects.
        if (!TextContent.TryDecode(File.ReadAllBytes(processFile), out var decoded))
            throw new InvalidDataException($"Save {processFile} as UTF-8 before upgrading.");
        var text = decoded.Value;
        XDocument doc;
        try
        {
            doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "fiksArkiv.unreadableProcess",
                    $"Could not parse {AppPaths.ProjectRelative(AppPaths.Process)} ({ex.Message}); skipped the Fiks Arkiv gateway check.",
                    [UpgradeEvidence.File(AppPaths.Process, ex.LineNumber)]
                )
            );
            return;
        }

        foreach (var process in doc.Root?.Elements().Where(e => e.Name.LocalName == "process") ?? [])
        {
            var elementsById = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var element in process.Elements())
            {
                if (element.Attribute("id")?.Value is { } id)
                    elementsById[id] = element;
            }

            var flows = new List<(string Source, string Target)>();
            foreach (var flow in process.Elements().Where(e => e.Name.LocalName == "sequenceFlow"))
            {
                if (
                    flow.Attribute("sourceRef")?.Value is { } source
                    && flow.Attribute("targetRef")?.Value is { } target
                )
                {
                    flows.Add((source, target));
                }
            }

            var outgoing = flows.ToLookup(flow => flow.Source, flow => flow.Target, StringComparer.Ordinal);
            var tasks = process
                .Elements()
                .Where(element =>
                    element.Name.LocalName == "serviceTask"
                    && string.Equals(GetAltinnTaskType(element), "fiksArkiv", StringComparison.OrdinalIgnoreCase)
                );
            foreach (var task in tasks)
            {
                if (task.Attribute("id")?.Value is not { } taskId)
                    continue;

                var taskSite = new UpgradeEvidence(AppPaths.Process, ((IXmlLineInfo)task).LineNumber, taskId);
                var targets = outgoing[taskId]
                    .Select(id => (Id: id, Element: elementsById.GetValueOrDefault(id)?.Name.LocalName))
                    .ToList();
                if (targets.Count == 0 || targets.Exists(target => target.Element != "exclusiveGateway"))
                {
                    findings.Add(
                        UpgradeFinding.Manual(
                            "fiksArkiv.addGateway",
                            $"The Fiks Arkiv task '{taskId}' is not followed by an exclusive gateway. In v9 the task always "
                                + "moves the process on when it concludes, with the success action once the archive confirms "
                                + "the record and with 'reject' when the archiving cannot succeed, and the app refuses to "
                                + "start until a gateway right after the task separates the two. Add an exclusive gateway "
                                + "with a default flow for the confirmed case and a flow with "
                                + "[\"equals\", [\"gatewayAction\"], \"reject\"] to where someone follows a rejected case up.",
                            [taskSite, .. targets.Select(target => new UpgradeEvidence(AppPaths.Process, 0, target.Id))]
                        )
                    );
                    continue;
                }

                foreach (var gateway in targets)
                {
                    var exits = outgoing[gateway.Id].ToList();
                    if (exits.Count >= 2)
                        continue;
                    findings.Add(
                        UpgradeFinding.Manual(
                            "fiksArkiv.addGatewayExit",
                            $"The exclusive gateway '{gateway.Id}' after the Fiks Arkiv task '{taskId}' has fewer than two "
                                + "outgoing flows, and the v9 app refuses to start until it has at least two: a default flow "
                                + "for the confirmed case and a flow with [\"equals\", [\"gatewayAction\"], \"reject\"] to "
                                + "where someone follows a rejected case up.",
                            [
                                taskSite,
                                new(AppPaths.Process, 0, gateway.Id),
                                .. exits.Select(id => new UpgradeEvidence(AppPaths.Process, 0, id)),
                            ]
                        )
                    );
                }
            }
        }
    }

    private static IEnumerable<string> EnumerateAppSettingsFiles(string appFolder)
    {
        if (!Directory.Exists(appFolder))
            return [];
        return Directory.EnumerateFiles(appFolder, AppPaths.AppSettingsFilePattern, SearchOption.TopDirectoryOnly);
    }

    /// <summary>Whether the setting belongs in the object named <paramref name="owner"/>.</summary>
    private static bool Holds(string owner, string setting) =>
        owner.Equals("SuccessHandling", StringComparison.OrdinalIgnoreCase)
        || (setting == MoveToNextTask && owner.Equals("ErrorHandling", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Matches a whole line of the form <c>"moveToNextTask": true,</c> (one of the removed settings, value
    /// true/false, quoted or not, comma optional) and nothing else, so removing the line cannot take other
    /// content with it.
    /// </summary>
    private static bool TryParseSettingLine(string line, out string setting, out bool value)
    {
        value = false;
        var trimmed = line.Trim();
        setting =
            _settingNames.FirstOrDefault(name => trimmed.StartsWith($"\"{name}\"", StringComparison.OrdinalIgnoreCase))
            ?? "";
        if (setting.Length == 0)
            return false;

        var key = $"\"{setting}\"";
        var rest = trimmed[key.Length..].TrimStart();
        if (!rest.StartsWith(':'))
            return false;

        rest = rest[1..].TrimStart().TrimEnd(',').TrimEnd().Trim('"');
        if (!bool.TryParse(rest, out value))
            return false;
        return true;
    }

    /// <summary>
    /// Follows the braces on a line to know which property's object the following lines belong to. An
    /// object opened on a line that names a property (<c>"successHandling": {</c>) is owned by that
    /// property; any other <c>{</c> (an array item, a value on its own line) is anonymous. Braces inside
    /// strings and JSON comments are skipped.
    /// </summary>
    private static void TrackOwners(string line, Stack<string?> owners, ref bool inBlockComment)
    {
        var trimmed = line.Trim();
        string? namedProperty = null;
        if (!inBlockComment && trimmed.StartsWith('"'))
        {
            var closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote > 0 && trimmed[(closingQuote + 1)..].TrimStart().StartsWith(':'))
                namedProperty = trimmed[1..closingQuote];
        }

        var inString = false;
        var firstOpenOnLine = true;
        var skipEscaped = false;
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            if (inBlockComment)
            {
                if (c == '*' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    inBlockComment = false;
                    i += 2;
                    continue;
                }
                i++;
                continue;
            }
            if (skipEscaped)
            {
                skipEscaped = false;
                i++;
                continue;
            }
            if (c == '\\' && inString)
            {
                skipEscaped = true;
                i++;
                continue;
            }
            if (c == '"')
            {
                inString = !inString;
                i++;
                continue;
            }
            if (inString)
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < line.Length)
            {
                if (line[i + 1] == '/')
                    break;
                if (line[i + 1] == '*')
                {
                    inBlockComment = true;
                    i += 2;
                    continue;
                }
            }

            if (c == '{')
            {
                owners.Push(firstOpenOnLine ? namedProperty : null);
                firstOpenOnLine = false;
            }
            else if (c == '}' && owners.Count > 0)
            {
                owners.Pop();
            }
            i++;
        }
    }

    private static string NextMeaningfulLine(string[] lines, int from)
    {
        for (var i = from + 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.Length > 0)
                return trimmed;
        }
        return string.Empty;
    }

    private static string? GetAltinnTaskType(XElement task) =>
        task.Element(XName.Get("extensionElements", task.Name.NamespaceName))
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value.Trim();
}
