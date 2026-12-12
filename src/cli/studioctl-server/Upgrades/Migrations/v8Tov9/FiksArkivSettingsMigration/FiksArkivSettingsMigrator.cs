using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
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
    private const string MoveToNextTask = nameof(FiksSetting.MoveToNextTask);
    private const string MarkInstanceComplete = nameof(FiksSetting.MarkInstanceComplete);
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
        var edits = new List<DocumentEdit>();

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
    private static async Task StripRemovedSettings(string file, List<UpgradeFinding> findings, List<DocumentEdit> edits)
    {
        var (original, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(file));
        if (!_settingNames.Any(name => original.Contains(name, StringComparison.OrdinalIgnoreCase)))
            return;

        var fileName = Path.GetFileName(file);
        var lines = original.Split('\n');
        var kept = new List<string>(lines.Length);
        var owners = new Stack<string?>();
        var removed = new List<FiksFlag>();

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var owner = owners.Count > 0 ? owners.Peek() : null;

            if (TryParseSettingLine(line, out var setting, out var value))
            {
                if (owner is { } handler && Holds(handler, setting))
                {
                    removed.Add(new FiksFlag(handler, Key(setting), value, i + 1));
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
                _settingNames.FirstOrDefault(name =>
                    line.Contains($"\"{name}\"", StringComparison.OrdinalIgnoreCase)
                ) is
                { } unparsed
            )
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "fiksArkiv.removeInlineSetting",
                        new FiksInlineSetting(Key(unparsed)),
                        fileName,
                        [UpgradeEvidence.InApp(fileName, i + 1, unparsed)]
                    )
                );
            }

            TrackOwners(line, owners);
            kept.Add(line);
        }

        if (removed.Count == 0)
            return;

        var result = string.Join('\n', kept);
        try
        {
            using var _ = JsonDocument.Parse(result);
        }
        catch (JsonException ex)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "fiksArkiv.invalidRemoval",
                    new FiksInvalidRemoval([.. removed], ProcessReadFailure.From(ex)),
                    fileName,
                    [.. removed.Select(flag => flag.Site(fileName))]
                )
            );
            return;
        }

        edits.Add(Utf8TextFile.ReplaceText(file, original, result, hadBom));
        foreach (var flag in removed)
            findings.Add(ReviewRemoval(fileName, flag));
    }

    private static FiksSetting Key(string name) =>
        name switch
        {
            MoveToNextTask => FiksSetting.MoveToNextTask,
            MarkInstanceComplete => FiksSetting.MarkInstanceComplete,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

    // Once the obsolete flag is gone the process alone cannot reveal its v8 behavior.
    // Keep those decisions separate from a missing gateway that a later run can still see.
    private static UpgradeFinding ReviewRemoval(string file, FiksFlag flag)
    {
        var site = flag.Site(file);
        if (flag.Setting == FiksSetting.MarkInstanceComplete)
            return UpgradeFinding.Review("fiksArkiv.removedConfirmation", flag, file, [site]);
        if (flag.Enabled)
            return UpgradeFinding.Review("fiksArkiv.removedAutomaticTransition", flag, file, [site]);

        var success = flag.Handler.Equals("SuccessHandling", StringComparison.OrdinalIgnoreCase);
        return UpgradeFinding.ReviewChange(
            success ? "fiksArkiv.reviewSuccessTransition" : "fiksArkiv.reviewErrorTransition",
            flag,
            file,
            [site]
        );
    }

    /// <summary>
    /// Advisory: a Fiks Arkiv task must be followed by an exclusive gateway in v9, or the app refuses to
    /// start. Never rewrites the process, because where a rejected case should go is the app team's call.
    /// </summary>
    private void AdviseOnProcessShape(List<UpgradeFinding> findings)
    {
        var processFile = AppFiles.Find(_projectFolder, AppPaths.Process);
        if (processFile is null)
            return;

        // Strict decode, same as the process rewriters: refuse non-UTF-8 rather than misread it, and strip
        // the BOM XDocument.Parse rejects.
        var (text, _) = Utf8TextFile.Decode(File.ReadAllBytes(processFile));
        XDocument doc;
        try
        {
            doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            findings.Add(
                UpgradeFinding.Review(
                    "fiksArkiv.unreadableProcess",
                    ProcessReadFailure.From(ex),
                    evidence: [UpgradeEvidence.File(AppPaths.Process, ex.LineNumber)]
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

                var taskSite = ProcessEvidence.Task(taskId, "fiksArkiv", ((IXmlLineInfo)task).LineNumber);
                var targets = outgoing[taskId]
                    .Select(id => new FiksRouteTarget(id, elementsById.GetValueOrDefault(id)?.Name.LocalName))
                    .ToList();
                if (targets.Count == 0 || targets.Exists(target => target.Element != "exclusiveGateway"))
                {
                    findings.Add(
                        UpgradeFinding.Manual(
                            "fiksArkiv.addGateway",
                            new FiksTaskRoute([.. targets]),
                            taskId,
                            [taskSite, .. targets.Select(target => ProcessEvidence.Element(target.Id))]
                        )
                    );
                    continue;
                }

                foreach (var gateway in targets)
                {
                    var exits = outgoing[gateway.Id];
                    if (exits.Count() >= 2)
                        continue;
                    findings.Add(
                        UpgradeFinding.Manual(
                            "fiksArkiv.addGatewayExit",
                            new FiksGatewayRoute(gateway.Id, [.. exits]),
                            taskId,
                            [taskSite, ProcessEvidence.Element(gateway.Id), .. exits.Select(ProcessEvidence.Element)]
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
    /// strings are skipped.
    /// </summary>
    private static void TrackOwners(string line, Stack<string?> owners)
    {
        var trimmed = line.Trim();
        string? namedProperty = null;
        if (trimmed.StartsWith('"'))
        {
            var closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote > 0 && trimmed[(closingQuote + 1)..].TrimStart().StartsWith(':'))
                namedProperty = trimmed[1..closingQuote];
        }

        var inString = false;
        var firstOpenOnLine = true;
        var skipEscaped = false;
        foreach (var c in line)
        {
            if (skipEscaped)
            {
                skipEscaped = false;
                continue;
            }
            if (c == '\\' && inString)
            {
                skipEscaped = true;
                continue;
            }
            if (c == '"')
            {
                inString = !inString;
                continue;
            }
            if (inString)
                continue;

            if (c == '{')
            {
                owners.Push(firstOpenOnLine ? namedProperty : null);
                firstOpenOnLine = false;
            }
            else if (c == '}' && owners.Count > 0)
            {
                owners.Pop();
            }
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
