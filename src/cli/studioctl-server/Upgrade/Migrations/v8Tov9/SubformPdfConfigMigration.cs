using System.Globalization;
using System.Security;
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

    /// <summary>
    /// A task to rewrite, with the subform's UI folder its component copy names, and the data type to give that
    /// folder when its settings have none.
    /// </summary>
    private sealed record SubformPlan(
        string TaskId,
        XElement ComponentIdElement,
        XElement? DataTypeIdElement,
        string UiFolder,
        SubformCopy Copy,
        string? DataTypeToAdd
    );

    /// <summary>
    /// Runs the migration. Warnings describe what was rewritten; a to-do names a task that was left unchanged, or a
    /// subform folder whose data type needs checking, and what to do about it. No messages means there was no
    /// subform PDF task to migrate.
    /// </summary>
    public static async Task<MigrationResult> Plan(UpgradeApp app, CancellationToken cancellationToken = default)
    {
        var builder = new MigrationResultBuilder();

        var processFile = await app.Read(app.InApp(AppPaths.ProjectRelative(AppPaths.Process)), cancellationToken);
        if (processFile is null)
            return builder.Build();

        var process = AppPaths.ProjectRelative(AppPaths.Process);
        if (!processFile.TryAsText(out var processDoc))
        {
            builder.Findings.Add(UnreadableProcess(process, "invalid UTF-8"));
            return builder.Build();
        }

        var text = processDoc.Text;
        XDocument doc;
        try
        {
            doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            builder.Findings.Add(UnreadableProcess(process, ex.Message));
            return builder.Build();
        }

        var tasks = SubformPdfTasks(doc).ToList();
        if (tasks.Count == 0)
            return builder.Build();

        if (app.Exists(app.UiPath.Combine(AppPaths.LayoutSetsFileName)))
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.pendingSubformLayouts",
                    $"Left the subform PDF task(s) [{string.Join(", ", tasks.Select(t => t.TaskId))}] unchanged, because "
                        + "layout-sets.json is still there. Resolve what kept it, then run the upgrade again.",
                    [
                        UpgradeEvidence.File(AppPaths.LayoutSets, symbol: "sets"),
                        .. tasks.Select(t => SubformSite(t.TaskId, t.Config)),
                    ]
                )
            );
            return builder.Build();
        }

        var workspace = await LayoutMigrationWorkspace.Load(app, cancellationToken);
        var folders = new Dictionary<string, SubformSettings>(StringComparer.Ordinal);
        var plans = new List<SubformPlan>();
        foreach (var (taskId, config) in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PlanTask(app, workspace, taskId, config, folders, builder) is { } plan)
                plans.Add(plan);
        }

        if (plans.Count == 0)
            return builder.Build();

        // Each line keeps its own line ending, which the XML parser's line numbers count whether it is LF, CRLF
        // or CR.
        string?[] lines = _lineEnd.Split(text);
        var applied = new List<SubformPlan>();
        foreach (var plan in plans)
        {
            if (TryRewriteLines(lines, plan, process, builder))
                applied.Add(plan);
        }

        if (applied.Count == 0)
            return builder.Build();

        var rewritten = string.Concat(lines);
        try
        {
            XDocument.Parse(rewritten);
        }
        catch (XmlException ex)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidSubformRewrite",
                    $"Rewriting the subform PDF tasks would make {process} invalid ({ex.Message}); left it unchanged. "
                        + $"Replace {ComponentIdName} and {DataTypeIdName} in each subformPdfConfig with {UiFolderName}, "
                        + "the UI folder of the subform.",
                    [.. applied.Select(t => SubformSite(t.TaskId, t.ComponentIdElement))]
                )
            );
            return builder.Build();
        }

        // The process is written before any copy is removed, so a failure leaves the v8 setup working.
        if (processDoc.ReplaceVerbatim(rewritten) is { } processEdit)
            builder.Edits.Add(processEdit);

        foreach (var plan in applied)
        {
            var (addedType, addedDefaultDataType) = folders.TryGetValue(plan.UiFolder, out var settings)
                ? settings.Include(plan, builder)
                : (false, null);
            var removedCopy = plan.Copy.Remove();
            var added = new List<string>(2);
            if (addedType)
                added.Add("\"type\": \"subform\"");
            if (addedDefaultDataType is { } model)
                added.Add($"\"defaultDataType\": \"{model}\"");

            var message =
                $"Subform PDF task '{plan.TaskId}' now names the subform's UI folder '{plan.UiFolder}' in "
                + $"{UiFolderName}, instead of the Subform component '{plan.ComponentIdElement.Value.Trim()}' in "
                + $"{ComponentIdName} and the data type in {DataTypeIdName}. The data type is the folder's "
                + "defaultDataType."
                + (added.Count == 0 ? "" : $" Added {string.Join(" and ", added)} to ui/{plan.UiFolder}/Settings.json.")
                + (removedCopy ? $" Removed the Subform component from ui/{plan.TaskId}, which v9 does not use." : "");
            builder.Findings.Add(
                UpgradeFinding.Warning(
                    "pdf.updatedSubformTask",
                    message,
                    [
                        SubformSite(plan.TaskId, plan.ComponentIdElement),
                        TaskSettingsEvidence(plan.UiFolder, "defaultDataType"),
                    ]
                )
            );
        }

        foreach (var folder in folders.Values)
            if (folder.Edit() is { } edit)
                builder.Edits.Add(edit);
        if (workspace is not null)
            builder.Edits.AddRange(workspace.PlanEdits(cancellationToken));

        builder.Findings.Add(
            UpgradeFinding.Warning(
                "pdf.subformMetadataKey",
                $"The PDFs that subform PDF task(s) [{string.Join(", ", applied.Select(t => t.TaskId))}] create carry the "
                    + $"metadata key {UiFolderName}, with the subform's UI folder, instead of {ComponentIdName}. Update "
                    + $"any system that receives these PDFs and reads {ComponentIdName}.",
                [.. applied.Select(t => SubformSite(t.TaskId, t.ComponentIdElement))]
            )
        );
        return builder.Build();
    }

    private static UpgradeFinding UnreadableProcess(string process, string reason) =>
        UpgradeFinding.Manual(
            "pdf.unreadableSubformTasks",
            $"Could not read {process} ({reason}); skipped the subform PDF task migration. Fix the file "
                + "and run the upgrade again.",
            [UpgradeEvidence.File(AppPaths.Process)]
        );

    private static UpgradeEvidence SubformSite(string taskId, XElement element) =>
        UpgradeEvidence.File(AppPaths.Process, ((IXmlLineInfo)element).LineNumber, taskId);

    private static UpgradeEvidence TaskSettingsEvidence(string folder, string symbol) =>
        UpgradeEvidence.File(
            UpgradeApp.IsPlainFolderName(folder) ? AppPaths.TaskSettings(folder) : AppPaths.Ui,
            symbol: symbol
        );

    private static string SubformManualFix(string taskId) =>
        $"In its subformPdfConfig, replace {ComponentIdName} and {DataTypeIdName} with "
        + $"<altinn:{UiFolderName}>, naming the UI folder of the subform, and remove the Subform component "
        + $"from ui/{taskId}, which v9 does not use.";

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
    private static SubformPlan? PlanTask(
        UpgradeApp app,
        LayoutMigrationWorkspace? workspace,
        string taskId,
        XElement config,
        Dictionary<string, SubformSettings> folders,
        MigrationResultBuilder builder
    )
    {
        var componentIds = config.Elements(_altinnNs + ComponentIdName).ToList();
        var dataTypeIds = config.Elements(_altinnNs + DataTypeIdName).ToList();
        var componentId = componentIds.Count == 1 ? componentIds[0].Value.Trim() : null;
        var site = SubformSite(taskId, config);
        var hasUiFolder = config.Element(_altinnNs + UiFolderName) is not null;
        if (componentIds.Count != 1 || dataTypeIds.Count > 1 || hasUiFolder || string.IsNullOrEmpty(componentId))
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidSubformConfig",
                    $"Left subform PDF task '{taskId}' unchanged, because its subformPdfConfig does not have exactly one "
                        + $"{ComponentIdName}, at most one {DataTypeIdName} and no {UiFolderName}. {SubformManualFix(taskId)}",
                    [site]
                )
            );
            return null;
        }

        AppPath? layouts = app.UiPath.TryCombineSegment(taskId, out var taskFolder)
            ? taskFolder.Combine(AppPaths.LayoutsFolderName)
            : null;
        if (workspace is not null && layouts is not null)
        {
            var unreadable = workspace
                .UnreadableFilesIn(layouts)
                .Select(issue => issue.Site)
                .Concat(workspace.ManualLayoutsIn(layouts).Select(file => UpgradeEvidence.File(file.EvidencePath)))
                .ToList();
            if (unreadable.Count > 0)
            {
                builder.Findings.Add(
                    UpgradeFinding.Manual(
                        "pdf.unreadableSubformPages",
                        $"Left subform PDF task '{taskId}' unchanged because its component could not be verified. Check {string.Join(", ", unreadable.Select(e => e.Path.Value))} and run the upgrade again.",
                        [site, .. unreadable]
                    )
                );
                return null;
            }
        }

        var copies = (workspace is not null && layouts is not null ? workspace.DocumentsIn(layouts) : [])
            .SelectMany(page => SubformCopiesOnPage(page, componentId))
            .ToList();
        if (copies.Count != 1)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.unresolvedSubformComponent",
                    $"Left subform PDF task '{taskId}' unchanged, because ui/{taskId}/layouts has "
                        + (copies.Count == 0 ? "no" : copies.Count.ToString(CultureInfo.InvariantCulture))
                        + $" Subform component with id '{componentId}', so the subform's UI folder is unknown. {SubformManualFix(taskId)}",
                    [site]
                )
            );
            return null;
        }

        var uiFolder = StringValue(copies[0].Component["layoutSet"]);
        if (
            string.IsNullOrWhiteSpace(uiFolder)
            || !app.UiPath.TryCombineSegment(uiFolder, out var subformFolder)
            || !app.DirectoryExists(subformFolder)
        )
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidSubformFolder",
                    $"Left subform PDF task '{taskId}' unchanged, because the Subform component '{componentId}' in "
                        + $"ui/{taskId} has layoutSet '{uiFolder}', which is not a UI folder. {SubformManualFix(taskId)}",
                    [site]
                )
            );
            return null;
        }

        var dataTypeId = dataTypeIds.Count == 1 ? dataTypeIds[0].Value.Trim() : null;
        var settingsPath = subformFolder.Combine(AppPaths.TaskSettingsFileName);
        if (!folders.TryGetValue(uiFolder, out var folder) && app.Read(settingsPath) is { } settingsFile)
        {
            if (V9TaskSettingsDocument.Parse(settingsFile.Bytes) is not { } document)
            {
                builder.Findings.Add(
                    UpgradeFinding.Manual(
                        "pdf.unreadableSubformSettings",
                        $"Left subform PDF task '{taskId}' unchanged because ui/{uiFolder}/Settings.json is unreadable "
                            + "or contains ambiguous declarations. Correct the settings and run the upgrade again.",
                        [site, TaskSettingsEvidence(uiFolder, "defaultDataType")]
                    )
                );
                return null;
            }
            folder = new SubformSettings(settingsFile, document);
            folders.Add(uiFolder, folder);
        }

        var settings = folder?.Document;
        var defaultDataType = settings?.DefaultDataType;
        var dataTypeToAdd =
            settings is { HasDefaultDataType: false } && !string.IsNullOrEmpty(dataTypeId) ? dataTypeId : null;
        if (
            dataTypeToAdd is null
            && (defaultDataType is null || (dataTypeId is not null && defaultDataType != dataTypeId))
        )
            builder.Findings.Add(DataTypeConflict(taskId, dataTypeId, uiFolder, defaultDataType));

        return new SubformPlan(
            taskId,
            componentIds[0],
            dataTypeIds.FirstOrDefault(),
            uiFolder,
            copies[0],
            dataTypeToAdd
        );
    }

    private static UpgradeFinding DataTypeConflict(
        string taskId,
        string? dataTypeId,
        string uiFolder,
        string? defaultDataType
    ) =>
        UpgradeFinding.Manual(
            "pdf.reviewSubformDataType",
            $"Subform PDF task '{taskId}' had "
                + (
                    string.IsNullOrEmpty(dataTypeId)
                        ? $"no {DataTypeIdName}, and"
                        : $"{DataTypeIdName} '{dataTypeId}', but"
                )
                + $" ui/{uiFolder}/Settings.json has "
                + (defaultDataType is null ? "no defaultDataType" : $"defaultDataType '{defaultDataType}'")
                + ". In v9 the task creates a PDF for each data element of the folder's defaultDataType, so set it to the "
                + "subform's data type.",
            [UpgradeEvidence.File(AppPaths.Process, symbol: taskId), TaskSettingsEvidence(uiFolder, "defaultDataType")]
        );

    /// <summary>
    /// Replaces the <c>subformComponentId</c> line with a <c>subformUiFolder</c> line and removes the
    /// <c>subformDataTypeId</c> line, leaving the rest of the file as it was. Each element must sit alone on its
    /// line; otherwise the task is left unchanged with a to-do. Removed lines, with their line endings, are set
    /// to null.
    /// </summary>
    private static bool TryRewriteLines(
        string?[] lines,
        SubformPlan plan,
        string process,
        MigrationResultBuilder builder
    )
    {
        var componentLine = LineIndex(plan.ComponentIdElement);
        var dataTypeLine = plan.DataTypeIdElement is { } dataType ? LineIndex(dataType) : (int?)null;

        var componentMatch = WholeLineElement(lines[componentLine], ComponentIdName);
        var dataTypeMatches =
            dataTypeLine is not { } index || WholeLineElement(lines[index], DataTypeIdName) is not null;
        if (componentMatch is null || !dataTypeMatches || componentLine == dataTypeLine)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.rewriteSubformLines",
                    $"Left subform PDF task '{plan.TaskId}' unchanged, because its {ComponentIdName} or {DataTypeIdName} "
                        + $"does not sit alone on a line of {process}. Replace both with "
                        + $"<altinn:{UiFolderName}>{SecurityElement.Escape(plan.UiFolder)}</altinn:{UiFolderName}>, and "
                        + $"remove ui/{plan.TaskId} unless its pages are wanted while the task runs.",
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

    // Only remove the exact component that established the new folder, after the process
    // rewrite has succeeded. The service task page step handles any page left empty.
    private sealed record SubformCopy(LayoutMigrationWorkspace.LayoutDocument Page, JsonObject Component)
    {
        internal bool Remove()
        {
            if (Component.Parent is not JsonArray components || !components.Remove(Component))
                return false;
            Page.MarkModified();
            return true;
        }
    }

    private static IEnumerable<SubformCopy> SubformCopiesOnPage(
        LayoutMigrationWorkspace.LayoutDocument page,
        string componentId
    )
    {
        if (
            page.Root is not JsonObject root
            || root["data"] is not JsonObject data
            || data["layout"] is not JsonArray components
        )
            yield break;
        foreach (var component in components.OfType<JsonObject>())
            if (IsSubform(component, componentId))
                yield return new SubformCopy(page, component);
    }

    // Several tasks may name one folder. Only tasks whose process edits succeeded contribute
    // to its settings. Preserve the first binding and report any task asking for another.
    private sealed class SubformSettings(AppFile file, V9TaskSettingsDocument document)
    {
        private bool _included;
        private string? _dataType;

        internal V9TaskSettingsDocument Document { get; } = document;

        internal (bool AddedType, string? AddedDefaultDataType) Include(
            SubformPlan task,
            MigrationResultBuilder builder
        )
        {
            var addType = !_included && !Document.HasLayoutType;
            _included = true;
            if (task.DataTypeToAdd is not { } requested)
                return (addType, null);
            if (_dataType is null)
            {
                _dataType = requested;
                return (addType, requested);
            }
            if (_dataType != requested)
                builder.Findings.Add(DataTypeConflict(task.TaskId, requested, task.UiFolder, _dataType));
            return (addType, null);
        }

        internal WorkspaceEdit? Edit() =>
            _included && Document.CompleteSubform(_dataType) is V9TaskSettingsEdit.Changed changed
                ? file.Replace(changed.Content.ToArray())
                : null;
    }

    private static bool IsSubform(JsonObject component, string componentId) =>
        string.Equals(StringValue(component["type"]), "Subform", StringComparison.OrdinalIgnoreCase)
        && StringValue(component["id"]) == componentId;

    private static string? StringValue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
