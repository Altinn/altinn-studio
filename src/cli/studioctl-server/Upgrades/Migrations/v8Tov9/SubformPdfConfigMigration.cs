using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Rewrites each <c>subformPdf</c> service task to the v9 configuration. In v8 the task names a Subform
/// component (<c>subformComponentId</c>) and a data type (<c>subformDataTypeId</c>), and its own UI folder holds
/// a copy of that component, whose <c>layoutSet</c> names the subform's UI folder. In v9 the task names that
/// folder directly in <c>subformUiFolder</c>, takes the data type from the folder's <c>defaultDataType</c>, and
/// needs no UI folder of its own.
///
/// Runs after the layout-set conversion, so the task's UI folder is <c>ui/&lt;taskId&gt;</c> and a subform's
/// folder is named after its layout set. The copy is removed from the task's folder. The service task page step,
/// which runs later, deals with what the folder still holds, as it does for every service task.
/// </summary>
internal static class SubformPdfConfigMigration
{
    internal const string ComponentIdName = "subformComponentId";
    internal const string DataTypeIdName = "subformDataTypeId";
    internal const string UiFolderName = "subformUiFolder";
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    /// <summary>Matches after each line ending: LF, CRLF or CR.</summary>
    private static readonly Regex _lineEnd = new(@"(?<=\r\n|\r(?!\n)|\n)", RegexOptions.CultureInvariant);

    private static readonly JsonDocumentOptions _layoutOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// A task to rewrite, with the subform's UI folder its component copy names, and the data type to give that
    /// folder when its settings have none.
    /// </summary>
    private sealed record Plan(
        string TaskId,
        XElement ComponentIdElement,
        XElement? DataTypeIdElement,
        string UiFolder,
        string TaskFolder,
        string? DataTypeToAdd
    );

    /// <summary>
    /// Runs the migration. Warnings describe what was rewritten; a to-do names a task that was left unchanged, or a
    /// subform folder whose data type needs checking, and what to do about it. No messages means there was no
    /// subform PDF task to migrate.
    /// </summary>
    public static async Task<MigrationResult> Migrate(string projectFolder, CandidateWriter edits = default)
    {
        var log = new MigrationLog();

        var processFile = AppFiles.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return log.Result;

        string text;
        bool hadBom;
        XDocument doc;
        try
        {
            (text, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(processFile));
            doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or XmlException)
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.unreadableSubformTasks",
                    ProcessReadFailure.From(ex),
                    evidence: [ProcessEvidence.Document]
                )
            );
            return log.Result;
        }

        var tasks = SubformPdfTasks(doc).ToList();
        if (tasks.Count == 0)
            return log.Result;

        var uiPath = AppFiles.UiDirectory(projectFolder);
        if (File.Exists(Path.Combine(uiPath, AppPaths.LayoutSetsFileName)))
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.pendingSubformLayouts",
                    evidence:
                    [
                        new(AppPaths.LayoutSets, 0, "sets"),
                        .. tasks.Select(t => SubformSite(t.TaskId, t.Config)),
                    ]
                )
            );
            return log.Result;
        }

        var plans = new List<Plan>();
        foreach (var (taskId, config) in tasks)
        {
            if (PlanTask(uiPath, taskId, config, log) is { } plan)
                plans.Add(plan);
        }

        if (plans.Count == 0)
            return log.Result;

        // Each line keeps its own line ending, which the XML parser's line numbers count whether it is LF, CRLF
        // or CR.
        string?[] lines = _lineEnd.Split(text);
        var applied = new List<Plan>();
        foreach (var plan in plans)
        {
            if (TryRewriteLines(lines, plan, log))
                applied.Add(plan);
        }

        if (applied.Count == 0)
            return log.Result;

        var rewritten = string.Concat(lines);
        try
        {
            XDocument.Parse(rewritten);
        }
        catch (XmlException ex)
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidSubformRewrite",
                    ProcessReadFailure.From(ex),
                    evidence: [.. applied.Select(t => SubformSite(t.TaskId, t.ComponentIdElement))]
                )
            );
            return log.Result;
        }

        // The process is written before any copy is removed, so a failure leaves the v8 setup working.
        Utf8TextFile.Write(processFile, rewritten, hadBom, edits);

        var workspace = await LayoutMigrationWorkspace.Load(projectFolder);
        foreach (var plan in applied)
        {
            var added = await CompleteSubformSettings(uiPath, plan, log, edits);
            var copiesRemoved = workspace is null ? 0 : RemoveCopy(workspace, plan);
            log.Add(
                UpgradeFinding.Review(
                    "pdf.updatedSubformTask",
                    new SubformTaskChange(plan.UiFolder, plan.ComponentIdElement.Value.Trim(), added, copiesRemoved),
                    plan.TaskId,
                    [
                        SubformSite(plan.TaskId, plan.ComponentIdElement),
                        ProcessEvidence.TaskSettings(plan.UiFolder, "defaultDataType"),
                    ]
                )
            );
        }

        if (workspace is not null)
            edits.Apply(workspace.PlanEdits());

        log.Add(
            UpgradeFinding.Review(
                "pdf.subformMetadataKey",
                evidence: [.. applied.Select(t => SubformSite(t.TaskId, t.ComponentIdElement))]
            )
        );
        return log.Result;
    }

    private static UpgradeEvidence SubformSite(string taskId, XElement element) =>
        ProcessEvidence.Task(taskId, "subformPdf", ((IXmlLineInfo)element).LineNumber);

    private static IEnumerable<(string TaskId, XElement Config)> SubformPdfTasks(XDocument doc)
    {
        foreach (var process in doc.Root?.Elements().Where(e => e.Name.LocalName == "process") ?? [])
        {
            foreach (var task in process.Elements())
            {
                var extension = task.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "extensionElements")
                    ?.Element(_altinnNs + "taskExtension");
                if (
                    extension?.Element(_altinnNs + "taskType")?.Value.Trim() != "subformPdf"
                    || task.Attribute("id")?.Value is not { } taskId
                    || extension.Element(_altinnNs + "subformPdfConfig") is not { } config
                )
                {
                    continue;
                }

                // A task with neither old setting is already on the v9 configuration.
                if (
                    config.Element(_altinnNs + ComponentIdName) is null
                    && config.Element(_altinnNs + DataTypeIdName) is null
                )
                    continue;

                yield return (taskId, config);
            }
        }
    }

    /// <summary>
    /// Finds the subform's UI folder through the component copy in the task's own folder, or reports why it
    /// cannot (as a to-do) and returns null.
    /// </summary>
    private static Plan? PlanTask(string uiPath, string taskId, XElement config, MigrationLog log)
    {
        var componentIds = config.Elements(_altinnNs + ComponentIdName).ToList();
        var dataTypeIds = config.Elements(_altinnNs + DataTypeIdName).ToList();
        var componentId = componentIds.Count == 1 ? componentIds[0].Value.Trim() : null;
        var site = SubformSite(taskId, config);
        var hasUiFolder = config.Element(_altinnNs + UiFolderName) is not null;
        if (componentIds.Count != 1 || dataTypeIds.Count > 1 || hasUiFolder || string.IsNullOrEmpty(componentId))
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidSubformConfig",
                    new SubformDeclarations(componentIds.Count, dataTypeIds.Count, hasUiFolder, componentId),
                    taskId,
                    [site]
                )
            );
            return null;
        }

        var taskFolder = Path.Combine(uiPath, taskId);
        var copies = Directory.Exists(Path.Combine(taskFolder, AppPaths.LayoutsFolderName))
            ? Directory
                .EnumerateFiles(Path.Combine(taskFolder, AppPaths.LayoutsFolderName), "*.json")
                .SelectMany(file => Components(file) ?? [])
                .Where(component => IsSubform(component, componentId))
                .ToList()
            : [];

        if (copies.Count != 1)
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.unresolvedSubformComponent",
                    new SubformCopies(componentId, copies.Count),
                    taskId,
                    [site]
                )
            );
            return null;
        }

        var uiFolder = StringValue(copies[0]["layoutSet"]);
        if (
            string.IsNullOrWhiteSpace(uiFolder)
            || uiFolder.IndexOfAny(['/', '\\']) >= 0
            || uiFolder is "." or ".."
            || !Directory.Exists(Path.Combine(uiPath, uiFolder))
        )
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidSubformFolder",
                    new SubformFolder(uiFolder, componentId),
                    taskId,
                    [site]
                )
            );
            return null;
        }

        var dataTypeId = dataTypeIds.Count == 1 ? dataTypeIds[0].Value.Trim() : null;
        var settingsFile = Path.Combine(uiPath, uiFolder, AppPaths.TaskSettingsFileName);
        V9TaskSettingsDocument? settings = null;
        if (File.Exists(settingsFile))
        {
            settings = V9TaskSettingsDocument.Parse(File.ReadAllBytes(settingsFile));
            if (settings is null)
            {
                log.Add(
                    UpgradeFinding.Manual(
                        "pdf.unreadableSubformSettings",
                        new SubformFolder(uiFolder, componentId),
                        taskId,
                        [site, ProcessEvidence.TaskSettings(uiFolder, "defaultDataType")]
                    )
                );
                return null;
            }
        }

        var defaultDataType = settings?.DefaultDataType;
        var dataTypeToAdd =
            settings is { HasDefaultDataType: false } && !string.IsNullOrEmpty(dataTypeId) ? dataTypeId : null;
        if (
            dataTypeToAdd is null
            && (defaultDataType is null || (dataTypeId is not null && defaultDataType != dataTypeId))
        )
            log.Add(DataTypeConflict(taskId, dataTypeId, uiFolder, defaultDataType));

        return new Plan(taskId, componentIds[0], dataTypeIds.FirstOrDefault(), uiFolder, taskFolder, dataTypeToAdd);
    }

    private static UpgradeFinding DataTypeConflict(
        string taskId,
        string? dataTypeId,
        string uiFolder,
        string? defaultDataType
    ) =>
        UpgradeFinding.Manual(
            "pdf.reviewSubformDataType",
            new SubformDataType(uiFolder, dataTypeId, defaultDataType),
            taskId,
            [ProcessEvidence.Task(taskId, "subformPdf"), ProcessEvidence.TaskSettings(uiFolder, "defaultDataType")]
        );

    /// <summary>
    /// Replaces the <c>subformComponentId</c> line with a <c>subformUiFolder</c> line and removes the
    /// <c>subformDataTypeId</c> line, leaving the rest of the file as it was. Each element must sit alone on its
    /// line; otherwise the task is left unchanged with a to-do. Removed lines, with their line endings, are set
    /// to null.
    /// </summary>
    private static bool TryRewriteLines(string?[] lines, Plan plan, MigrationLog log)
    {
        var componentLine = LineIndex(plan.ComponentIdElement);
        var dataTypeLine = plan.DataTypeIdElement is { } dataType ? LineIndex(dataType) : (int?)null;

        var componentMatch = WholeLineElement(lines[componentLine], ComponentIdName);
        var dataTypeMatches =
            dataTypeLine is not { } index || WholeLineElement(lines[index], DataTypeIdName) is not null;
        if (componentMatch is null || !dataTypeMatches || componentLine == dataTypeLine)
        {
            log.Add(
                UpgradeFinding.Manual(
                    "pdf.rewriteSubformLines",
                    new SubformFolder(plan.UiFolder, plan.ComponentIdElement.Value.Trim()),
                    plan.TaskId,
                    [SubformSite(plan.TaskId, plan.ComponentIdElement)]
                )
            );
            return false;
        }

        var line = lines[componentLine] ?? "";
        var lineEnd = line[line.TrimEnd('\r', '\n').Length..];
        var indent = componentMatch.Groups["indent"].Value;
        var prefix = componentMatch.Groups["prefix"].Value;
        lines[componentLine] =
            $"{indent}<{prefix}{UiFolderName}>{SecurityElement.Escape(plan.UiFolder)}</{prefix}{UiFolderName}>{lineEnd}";
        if (dataTypeLine is { } removed)
            lines[removed] = null;
        return true;
    }

    private static int LineIndex(XElement element) => ((IXmlLineInfo)element).LineNumber - 1;

    private static Match? WholeLineElement(string? line, string localName)
    {
        if (line is null)
            return null;
        var match = Regex.Match(
            line.TrimEnd('\r', '\n'),
            $@"^(?<indent>\s*)<(?<prefix>[\w.-]+:){localName}>[^<]*</\k<prefix>{localName}>\s*$",
            RegexOptions.CultureInvariant
        );
        return match.Success ? match : null;
    }

    /// <summary>
    /// Removes the Subform component copy from the layouts in the task's UI folder, and returns how many it
    /// removed. A page left empty stays for the service task page step, which removes it.
    /// </summary>
    private static int RemoveCopy(LayoutMigrationWorkspace workspace, Plan plan)
    {
        var componentId = plan.ComponentIdElement.Value.Trim();
        var layouts = workspace.DocumentsIn(Path.Combine(plan.TaskFolder, AppPaths.LayoutsFolderName)).ToHashSet();
        return workspace
            .ApplyDocuments(document =>
            {
                if (!layouts.Contains(document) || document.Root["data"]?["layout"] is not JsonArray components)
                    return 0;
                var copies = components.OfType<JsonObject>().Where(c => IsSubform(c, componentId)).ToList();
                foreach (var copy in copies)
                    components.Remove(copy);
                return copies.Count;
            })
            .Changes;
    }

    /// <summary>
    /// Adds <c>"type": "subform"</c>, which Altinn Studio finds subform folders by, to the subform folder's
    /// settings when they have no type, and the plan's data type as <c>defaultDataType</c> when they have none.
    /// Keeps the file's comments, byte order mark, line endings and final line ending. Returns what it added;
    /// settings that are missing or cannot be read are left alone.
    /// </summary>
    private static async Task<SubformSettingsChange> CompleteSubformSettings(
        string uiPath,
        Plan plan,
        MigrationLog log,
        CandidateWriter edits
    )
    {
        var settingsFile = Path.Combine(uiPath, plan.UiFolder, AppPaths.TaskSettingsFileName);
        if (!File.Exists(settingsFile))
            return default;

        // A previous task may already have completed this folder with a different binding.
        var original = await File.ReadAllBytesAsync(settingsFile);
        var settings = V9TaskSettingsDocument.Parse(original);
        if (settings is null)
            return default;
        if (plan.DataTypeToAdd is { } dataType && settings.HasDefaultDataType && settings.DefaultDataType != dataType)
            log.Add(DataTypeConflict(plan.TaskId, dataType, plan.UiFolder, settings.DefaultDataType));

        if (settings.CompleteSubform(plan.DataTypeToAdd) is not V9TaskSettingsEdit.Changed changed)
            return default;

        edits.Apply([new DocumentEdit(settingsFile, original, changed.Content.ToArray())]);
        return new SubformSettingsChange(
            !settings.HasLayoutType,
            settings.HasDefaultDataType ? null : plan.DataTypeToAdd
        );
    }

    /// <summary>The components of a layout file, or null when it is not a readable layout.</summary>
    private static List<JsonObject>? Components(string layoutFile)
    {
        try
        {
            var (text, _) = Utf8TextFile.Decode(File.ReadAllBytes(layoutFile));
            return JsonNode.Parse(text, documentOptions: _layoutOptions)?["data"]?["layout"] is JsonArray layout
                ? [.. layout.OfType<JsonObject>()]
                : null;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsSubform(JsonObject component, string componentId) =>
        string.Equals(StringValue(component["type"]), "Subform", StringComparison.OrdinalIgnoreCase)
        && StringValue(component["id"]) == componentId;

    private static string? StringValue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
