using Altinn.App.Analyzers.Metadata;
using Altinn.App.Analyzers.Process;
using Altinn.App.Analyzers.Utils;
using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers.Authorization;

/// <summary>
/// Checks what the app's PDFs show against who can read them. The app creates every PDF as the service owner and
/// stores it as <c>ref-data-as-pdf</c>, so a PDF shows what the service owner can read to everyone who can read the
/// instance's PDFs. Reports data from a data type with <c>actionRequiredToRead</c> that the PDF data type does not
/// require as well, and <c>authContext</c> expressions, which give the service owner's answer in a PDF.
/// <para>
/// What a PDF shows follows <c>PdfWrapper</c> and <c>PdfFromLayout</c> in the app frontend: a <c>pdf</c> service
/// task renders the <c>pdfLayoutName</c> layout of its own UI folder, or else the pages of the tasks in
/// <c>autoPdfTaskIds</c> without their <c>excludeFromPdf</c> pages and components. A <c>subformPdf</c> service task
/// renders its subform UI folder the same way, and the automatic PDF adds every top-level subform in a folder.
/// Summary, Summary2 and Subform components add what they show, without what a Summary2 hides with its overrides.
/// Components hidden by an expression count, since the expression may show them.
/// </para>
/// </summary>
internal static class PdfContentAccessUtils
{
    internal const string PdfDataType = "ref-data-as-pdf";
    private const string IncludeAllAttachments = "include-all";
    private const string FromTaskAttachments = "from-task";
    private static readonly string _globalSettingsPath = AppPaths.ProjectRelative(AppPaths.UiSettings);
    private static readonly string _resourcePrefix = AppPaths.ProjectRelative(AppPaths.Texts) + "/resource.";

    // The properties of a subform that it evaluates for each entry, against the entry's data.
    private static readonly HashSet<string> _subformEntryProperties = new(StringComparer.Ordinal)
    {
        "entryDisplayName",
        "tableColumns",
    };

    private static readonly HashSet<string> _attachmentComponents = new(StringComparer.Ordinal)
    {
        "FileUpload",
        "FileUploadWithTag",
        "ImageUpload",
    };

    internal static void CollectDiagnostics(
        ImmutableArray<AdditionalText> additionalFiles,
        CancellationToken token,
        List<Diagnostic> diagnostics
    )
    {
        var processFile = ProcessFile.FindSingle(additionalFiles);
        if (processFile is null || ProcessFile.TryParse(processFile, token) is not { } parsed)
        {
            return;
        }

        var appRoot = ProcessFile.AppRoot(processFile);
        var folders = UiFolder.LoadAll(additionalFiles, appRoot, token);
        if (folders.Count == 0)
        {
            return;
        }

        var globalSettingsFile = additionalFiles.FirstOrDefault(file =>
            AdditionalFiles.NormalizedPath(file) == appRoot + _globalSettingsPath
        );
        var globalHideAppName =
            globalSettingsFile is not null
            && UiFolder.TryParse(globalSettingsFile, token) is { Type: NanoJsonType.Object } globalSettings
                ? globalSettings.GetPropertyIgnoreCase("hideAppNameInPdf")
                : default;

        var texts = TextResources.Load(additionalFiles, appRoot, token);
        var metadataFile = MetadataFile.FindSingle(additionalFiles);
        var dataTypes = metadataFile is null ? null : MetadataFile.TryRead(metadataFile, token)?.DataTypes;
        var pdfAction = dataTypes?.Find(PdfDataType)?.ActionRequiredToRead;

        var reported = new HashSet<(string Path, int Start)>();
        var reportedRestricted = new HashSet<(string Path, int Start, string DataType)>();
        foreach (var (pdfTaskId, content) in FindPdfContent(parsed.Document, folders))
        {
            token.ThrowIfCancellationRequested();

            foreach (var shown in content.Components)
            {
                if (dataTypes is not null)
                {
                    foreach (var dataTypeId in DataTypesShownBy(shown, dataTypes, texts, pdfTaskId))
                    {
                        var action = dataTypes.Find(dataTypeId)?.ActionRequiredToRead;
                        if (action is null || string.Equals(action, pdfAction, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var anchor = shown.Component.GetProperty("id") is { Type: not NanoJsonType.Undefined } id
                            ? id
                            : shown.Component;
                        if (!reportedRestricted.Add((shown.Page.File.Path, anchor.Start, dataTypeId)))
                        {
                            continue;
                        }

                        diagnostics.Add(
                            Diagnostic.Create(
                                Diagnostics.Authorization.PdfShowsRestrictedData,
                                FileLocationHelper.GetLocation(shown.Page.File, anchor.Start, anchor.End),
                                $"Component '{shown.Id}'",
                                shown.Page.Folder.Name,
                                shown.Page.Name,
                                dataTypeId,
                                action,
                                pdfTaskId,
                                pdfAction is null
                                    ? "needs no action to read"
                                    : $"needs the action '{pdfAction}' instead"
                            )
                        );
                    }
                }

                foreach (var property in shown.RenderedProperties())
                {
                    ReportAuthContext(
                        diagnostics,
                        reported,
                        pdfTaskId,
                        shown.Page.File,
                        shown.Page.RelativePath,
                        $"Component '{shown.Id}'",
                        property.Value
                    );
                }
            }

            foreach (var page in content.Pages)
            {
                foreach (var property in page.PageProperties)
                {
                    ReportAuthContext(
                        diagnostics,
                        reported,
                        pdfTaskId,
                        page.File,
                        page.RelativePath,
                        "The page",
                        property
                    );
                }
            }

            foreach (var folder in content.SettingsFolders)
            {
                if (
                    folder.SettingsFile is { } settingsFile
                    && folder.HideAppNameInPdf is { Type: not NanoJsonType.Undefined } hideAppName
                )
                {
                    ReportAuthContext(
                        diagnostics,
                        reported,
                        pdfTaskId,
                        settingsFile,
                        $"{AdditionalFiles.UiPrefix}{folder.Name}/{AppPaths.TaskSettingsFileName}",
                        "hideAppNameInPdf",
                        hideAppName
                    );
                }
            }

            // A folder without its own hideAppNameInPdf uses the one in ui/Settings.json.
            if (
                globalSettingsFile is not null
                && globalHideAppName.Type != NanoJsonType.Undefined
                && content.SettingsFolders.TrueForAll(folder => folder.HideAppNameInPdf.Type == NanoJsonType.Undefined)
            )
            {
                ReportAuthContext(
                    diagnostics,
                    reported,
                    pdfTaskId,
                    globalSettingsFile,
                    _globalSettingsPath,
                    "hideAppNameInPdf",
                    globalHideAppName
                );
            }
        }
    }

    private static void ReportAuthContext(
        List<Diagnostic> diagnostics,
        HashSet<(string Path, int Start)> reported,
        string pdfTaskId,
        AdditionalText file,
        string relativePath,
        string subject,
        NanoJsonValue value
    )
    {
        foreach (var expression in FindExpressions(value, "authContext"))
        {
            if (!reported.Add((file.Path, expression.Start)))
            {
                continue;
            }

            var key = expression.EnumerateArray().Skip(1).FirstOrDefault() is { Type: NanoJsonType.String } argument
                ? argument.GetString()
                : "";
            diagnostics.Add(
                Diagnostic.Create(
                    Diagnostics.Authorization.PdfUsesAuthContext,
                    FileLocationHelper.GetLocation(file, expression.Start, expression.End),
                    subject,
                    relativePath,
                    key,
                    pdfTaskId
                )
            );
        }
    }

    /// <summary>Every PDF the process creates, with the PDF service task that creates it and what it shows.</summary>
    private static IEnumerable<(string TaskId, PdfContent Content)> FindPdfContent(
        System.Xml.Linq.XDocument document,
        Dictionary<string, UiFolder> folders
    )
    {
        foreach (var pdfTask in PdfServiceTaskUtils.FindPdfServiceTasks(document))
        {
            var content = new PdfContent(folders);
            if (folders.TryGetValue(pdfTask.Id, out var ownFolder))
            {
                content.SettingsFolders.Add(ownFolder);
            }

            if (
                ownFolder is not null
                && ownFolder.PdfLayoutName is { } pdfLayoutName
                && ownFolder.Pages.TryGetValue(pdfLayoutName, out var pdfLayout)
            )
            {
                content.AddPage(pdfLayout, RenderMode.Page, overrides: null);
            }
            else if (ownFolder?.PdfLayoutName is null)
            {
                foreach (var taskId in pdfTask.AutoPdfTaskIds)
                {
                    if (taskId != pdfTask.Id && folders.TryGetValue(taskId, out var folder))
                    {
                        content.AddFolder(folder, RenderMode.Automatic, overrides: null);
                    }
                }
            }

            yield return (pdfTask.Id, content);
        }

        foreach (var taskType in document.Descendants(ProcessFile.Altinn + "taskType"))
        {
            if (!string.Equals(taskType.Value.Trim(), PdfServiceTaskUtils.SubformPdfTaskType, StringComparison.Ordinal))
            {
                continue;
            }

            var task = ProcessFile.FindHostingTask(taskType);
            var uiFolder = taskType
                .Parent?.Element(ProcessFile.Altinn + "subformPdfConfig")
                ?.Element(ProcessFile.Altinn + "subformUiFolder")
                ?.Value;
            if (
                task?.Attribute("id")?.Value is not { Length: > 0 } id
                || uiFolder is null
                || !folders.TryGetValue(uiFolder, out var folder)
            )
            {
                continue;
            }

            var content = new PdfContent(folders);
            content.SettingsFolders.Add(folder);
            if (folder.PdfLayoutName is { } pdfLayoutName && folder.Pages.TryGetValue(pdfLayoutName, out var page))
            {
                content.AddPage(page, RenderMode.Page, overrides: null);
            }
            else
            {
                content.AddFolder(folder, RenderMode.Automatic, overrides: null);
            }

            yield return (id, content);
        }
    }

    /// <summary>
    /// The data types a component shows data from: the data types of its data model bindings,
    /// <c>dataModel</c> expressions and the <c>dataModel</c> variables of the texts it uses, where one without a
    /// data type reads the UI folder's <c>defaultDataType</c>, and the data types of the attachments it lists. A
    /// subform's <c>entryDisplayName</c> and table cells read each entry instead, and count only where the PDF shows
    /// the subform's entries or its table.
    /// </summary>
    private static IEnumerable<string> DataTypesShownBy(
        ShownComponent shown,
        MetadataDataTypes dataTypes,
        TextResources texts,
        string pdfTaskId
    )
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var defaultDataType = shown.Page.Folder.DefaultDataType;

        if (shown.Component.GetProperty("dataModelBindings") is { Type: NanoJsonType.Object } bindings)
        {
            foreach (var binding in bindings.EnumerateObject())
            {
                if (binding.Value.Type == NanoJsonType.String && defaultDataType is not null)
                {
                    result.Add(defaultDataType);
                }
                else if (binding.Value.Type == NanoJsonType.Object)
                {
                    if (binding.Value.GetProperty("dataType") is { Type: NanoJsonType.String } dataType)
                    {
                        result.Add(dataType.GetString());
                    }
                    else if (defaultDataType is not null)
                    {
                        result.Add(defaultDataType);
                    }
                }
            }
        }

        var rendered = shown
            .RenderedProperties()
            .Where(property => shown.Type != "Summary2" || property.Name != "overrides")
            .ToList();
        foreach (var property in rendered)
        {
            var reads =
                shown.Type == "Subform" && _subformEntryProperties.Contains(property.Name)
                    ? shown.EntryDataType
                    : defaultDataType;
            AddDataModelExpressionDataTypes(property.Value, reads, result);
        }

        result.UnionWith(
            texts.DataTypesReadBy(rendered, shown.Type == "Subform", defaultDataType, shown.EntryDataType)
        );

        // A Summary2's overrides render inside the components they apply to, in their data: another task's or a
        // subform entry's.
        foreach (var applied in shown.AppliedOverrides.GroupBy(applied => applied.DataType))
        {
            var properties = applied.Select(entry => entry.Property).ToList();
            foreach (var property in properties)
            {
                AddDataModelExpressionDataTypes(property.Value, applied.Key, result);
            }

            result.UnionWith(texts.DataTypesReadBy(properties, subform: false, applied.Key, entryDataType: null));
        }

        // A subform's table columns read each entry by query.
        if (
            shown.EntryDataType is not null
            && (shown.Views & SubformViews.Table) != 0
            && shown.Component.GetProperty("tableColumns") is { Type: NanoJsonType.Array } columns
            && columns
                .EnumerateArray()
                .Any(column =>
                    column.Type == NanoJsonType.Object
                    && column.GetProperty("cellContent") is { Type: NanoJsonType.Object } cell
                    && cell.GetProperty("query") is { Type: NanoJsonType.String }
                )
        )
        {
            result.Add(shown.EntryDataType);
        }

        if (_attachmentComponents.Contains(shown.Type))
        {
            // The frontend stores and lists an upload component's attachments under its id.
            result.Add(shown.Id);
        }
        else if (shown.Type == "AttachmentList")
        {
            foreach (var dataTypeId in AttachmentListDataTypes(shown.Component, dataTypes, pdfTaskId))
            {
                result.Add(dataTypeId);
            }
        }

        result.Remove(PdfDataType);
        return result;
    }

    /// <summary>
    /// Adds the data types the <c>dataModel</c> expressions in <paramref name="value"/> read, where one without a data
    /// type reads <paramref name="defaultDataType"/>.
    /// </summary>
    private static void AddDataModelExpressionDataTypes(
        NanoJsonValue value,
        string? defaultDataType,
        HashSet<string> result
    )
    {
        foreach (var expression in FindExpressions(value, "dataModel"))
        {
            var arguments = expression.EnumerateArray().ToList();
            if (arguments.Count < 3 || arguments[2].Type == NanoJsonType.Null)
            {
                if (defaultDataType is not null)
                {
                    result.Add(defaultDataType);
                }
            }
            else if (ConstantString(arguments[2]) is { } dataType)
            {
                result.Add(dataType);
            }
        }
    }

    /// <summary>
    /// The data types whose attachments an <c>AttachmentList</c> lists, like the frontend: not data types with
    /// <c>appLogic</c>, <c>app:owned</c> data or PDFs. No <c>dataTypeIds</c> or <c>include-all</c> lists all of them,
    /// and <c>from-task</c> those whose <c>taskIds</c> include the task the PDF is created in.
    /// </summary>
    private static IEnumerable<string> AttachmentListDataTypes(
        NanoJsonValue component,
        MetadataDataTypes dataTypes,
        string pdfTaskId
    )
    {
        var selectors = component.GetProperty("dataTypeIds") is { Type: NanoJsonType.Array } dataTypeIds
            ? dataTypeIds
                .EnumerateArray()
                .Where(value => value.Type == NanoJsonType.String)
                .Select(value => value.GetString())
                .ToList()
            : [];
        var includeAll = selectors.Count == 0 || selectors.Contains(IncludeAllAttachments);
        var fromTask = selectors.Contains(FromTaskAttachments);

        foreach (var dataType in dataTypes.All)
        {
            if (
                dataType.HasAppLogic
                || dataType.Id == PdfDataType
                || dataType.AllowedContributors?.Contains("app:owned") == true
            )
            {
                continue;
            }

            if (
                includeAll
                || selectors.Contains(dataType.Id)
                || (fromTask && dataType.TaskIds?.Any(taskId => taskId.Value == pdfTaskId) == true)
            )
            {
                yield return dataType.Id;
            }
        }
    }

    /// <summary>The expressions in <paramref name="value"/> that call <paramref name="function"/>.</summary>
    private static IEnumerable<NanoJsonValue> FindExpressions(NanoJsonValue value, string function)
    {
        if (value.Type == NanoJsonType.Array)
        {
            var items = value.EnumerateArray().ToList();
            if (items.Count > 0 && items[0].Type == NanoJsonType.String && items[0].GetString() == function)
            {
                yield return value;
            }

            foreach (var item in items)
            {
                foreach (var found in FindExpressions(item, function))
                {
                    yield return found;
                }
            }
        }
        else if (value.Type == NanoJsonType.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                foreach (var found in FindExpressions(property.Value, function))
                {
                    yield return found;
                }
            }
        }
    }

    /// <summary>
    /// The string an expression argument always evaluates to: a string, or a <c>concat</c> of such. <c>null</c> when
    /// it depends on data or on something else the build cannot know.
    /// </summary>
    private static string? ConstantString(NanoJsonValue value)
    {
        if (value.Type == NanoJsonType.String)
        {
            return value.GetString();
        }

        if (value.Type != NanoJsonType.Array)
        {
            return null;
        }

        var items = value.EnumerateArray().ToList();
        if (items.Count == 0 || items[0].Type != NanoJsonType.String || items[0].GetString() != "concat")
        {
            return null;
        }

        var result = new System.Text.StringBuilder();
        foreach (var item in items.Skip(1))
        {
            if (ConstantString(item) is not { } part)
            {
                return null;
            }

            result.Append(part);
        }

        return result.ToString();
    }

    /// <summary>
    /// The data types the app's texts read through <c>dataModel</c> variables, per language. A null data type is
    /// <c>dataModel.default</c>, the UI folder's <c>defaultDataType</c>. Like the frontend, a text whose value is the id
    /// of another text shows that text.
    /// </summary>
    private sealed class TextResources
    {
        private const string DataModelSource = "dataModel.";

        // The properties that name texts: textResourceBindings, grid cells, options, table headers, tab titles and
        // the empty field texts in Summary2 overrides.
        private static readonly HashSet<string> _textProperties = new(StringComparer.Ordinal)
        {
            "textResourceBindings",
            "text",
            "label",
            "description",
            "helpText",
            "headerContent",
            "title",
            "emptyFieldText",
        };

        private readonly List<Dictionary<string, TextResource>> _languages = [];
        private bool _hasVariables;

        internal static TextResources Load(
            ImmutableArray<AdditionalText> additionalFiles,
            string appRoot,
            CancellationToken token
        )
        {
            var result = new TextResources();
            var textsRoot = appRoot + _resourcePrefix;
            foreach (var file in additionalFiles)
            {
                var path = AdditionalFiles.NormalizedPath(file);
                if (
                    !path.StartsWith(textsRoot, StringComparison.Ordinal)
                    || !path.EndsWith(".json", StringComparison.Ordinal)
                    || UiFolder.TryParse(file, token) is not { Type: NanoJsonType.Object } texts
                    || texts.GetProperty("resources") is not { Type: NanoJsonType.Array } resources
                )
                {
                    continue;
                }

                var language = new Dictionary<string, TextResource>(StringComparer.Ordinal);
                foreach (var resource in resources.EnumerateArray())
                {
                    if (
                        resource.Type != NanoJsonType.Object
                        || resource.GetProperty("id") is not { Type: NanoJsonType.String } id
                    )
                    {
                        continue;
                    }

                    var dataTypes = new HashSet<string?>();
                    if (resource.GetProperty("variables") is { Type: NanoJsonType.Array } variables)
                    {
                        foreach (var variable in variables.EnumerateArray())
                        {
                            if (
                                variable.Type == NanoJsonType.Object
                                && variable.GetProperty("dataSource") is { Type: NanoJsonType.String } source
                                && source.GetString().StartsWith(DataModelSource, StringComparison.Ordinal)
                            )
                            {
                                var name = source.GetString().Substring(DataModelSource.Length);
                                dataTypes.Add(name == "default" ? null : name);
                            }
                        }
                    }

                    result._hasVariables |= dataTypes.Count > 0;
                    var value = resource.GetProperty("value") is { Type: NanoJsonType.String } text
                        ? text.GetString()
                        : null;
                    language[id.GetString()] = new TextResource(value, dataTypes);
                }

                result._languages.Add(language);
            }

            return result;
        }

        /// <summary>
        /// The data types read by the texts a component names in <paramref name="properties"/>: in its
        /// <c>textResourceBindings</c>, expressions there included, in the text properties of grid cells, options and
        /// table headers, in <c>text</c> expressions, and in the <c>cellContent.default</c> of a subform's columns.
        /// A variable without a data type reads <paramref name="pageDataType"/>, or, in a <c>text</c> expression in a
        /// subform's <c>entryDisplayName</c> or <c>cellContent.value</c>, <paramref name="entryDataType"/>, like the
        /// frontend evaluates those against each entry.
        /// </summary>
        internal IEnumerable<string> DataTypesReadBy(
            IEnumerable<NanoJsonProperty> properties,
            bool subform,
            string? pageDataType,
            string? entryDataType
        )
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (!_hasVariables)
            {
                return result;
            }

            var pageKeys = new HashSet<string>(StringComparer.Ordinal);
            var entryKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in properties)
            {
                if (subform && property.Name == "entryDisplayName")
                {
                    CollectTextKeys(property.Value, entryKeys, inText: false);
                }
                else if (subform && property.Name == "tableColumns" && property.Value.Type == NanoJsonType.Array)
                {
                    foreach (var column in property.Value.EnumerateArray())
                    {
                        CollectColumnTextKeys(column, pageKeys, entryKeys);
                    }
                }
                else
                {
                    CollectTextKeys(property.Value, pageKeys, _textProperties.Contains(property.Name));
                }
            }

            AddDataTypes(pageKeys, pageDataType, result);
            AddDataTypes(entryKeys, entryDataType, result);
            return result;
        }

        private static void CollectColumnTextKeys(
            NanoJsonValue column,
            HashSet<string> pageKeys,
            HashSet<string> entryKeys
        )
        {
            if (column.Type != NanoJsonType.Object)
            {
                return;
            }

            foreach (var property in column.EnumerateObject())
            {
                if (property.Name != "cellContent" || property.Value.Type != NanoJsonType.Object)
                {
                    CollectTextKeys(property.Value, pageKeys, _textProperties.Contains(property.Name));
                    continue;
                }

                foreach (var cell in property.Value.EnumerateObject())
                {
                    switch (cell.Name)
                    {
                        case "value":
                            CollectTextKeys(cell.Value, entryKeys, inText: false);
                            break;
                        // A column shows its default text when its cell has no value.
                        case "default" when cell.Value.Type == NanoJsonType.String:
                            pageKeys.Add(cell.Value.GetString());
                            break;
                        default:
                            CollectTextKeys(cell.Value, pageKeys, inText: false);
                            break;
                    }
                }
            }
        }

        private void AddDataTypes(HashSet<string> keys, string? defaultDataType, HashSet<string> result)
        {
            foreach (var language in _languages)
            {
                foreach (var key in keys)
                {
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    var current = key;
                    while (current is not null && visited.Add(current) && language.TryGetValue(current, out var text))
                    {
                        foreach (var dataType in text.DataTypes)
                        {
                            if ((dataType ?? defaultDataType) is { } read)
                            {
                                result.Add(read);
                            }
                        }

                        current = text.Value;
                    }
                }
            }
        }

        private static void CollectTextKeys(NanoJsonValue value, HashSet<string> keys, bool inText)
        {
            switch (value.Type)
            {
                case NanoJsonType.String when inText:
                    keys.Add(value.GetString());
                    break;
                case NanoJsonType.Array:
                    var items = value.EnumerateArray().ToList();
                    if (inText && ConstantString(value) is { } computed)
                    {
                        keys.Add(computed);
                    }

                    if (
                        items.Count >= 2
                        && items[0].Type == NanoJsonType.String
                        && items[0].GetString() == "text"
                        && ConstantString(items[1]) is { } key
                    )
                    {
                        keys.Add(key);
                    }

                    foreach (var item in items)
                    {
                        CollectTextKeys(item, keys, inText);
                    }
                    break;
                case NanoJsonType.Object:
                    foreach (var property in value.EnumerateObject())
                    {
                        CollectTextKeys(property.Value, keys, inText || _textProperties.Contains(property.Name));
                    }
                    break;
            }
        }

        private sealed record TextResource(string? Value, HashSet<string?> DataTypes);
    }

    /// <summary>The pages and components one PDF shows.</summary>
    private sealed class PdfContent(Dictionary<string, UiFolder> folders)
    {
        private readonly Dictionary<(string Folder, string Page, string Id), ShownComponent> _seen = [];
        private readonly HashSet<(
            string Folder,
            string Page,
            string Id,
            RenderMode Mode,
            SummaryOverrides? Overrides,
            bool Legacy
        )> _expanded = [];
        private readonly HashSet<(
            string Folder,
            string Page,
            RenderMode Mode,
            SummaryOverrides? Overrides
        )> _seenPages = [];
        private readonly HashSet<(string Folder, RenderMode Mode, SummaryOverrides? Overrides)> _seenFolders = [];

        internal List<ShownComponent> Components { get; } = [];
        internal List<UiPage> Pages { get; } = [];

        /// <summary>
        /// The UI folders whose Settings.json the PDF reads <c>hideAppNameInPdf</c> from: the PDF task's own folder,
        /// or the subform folder of a <c>subformPdf</c> task.
        /// </summary>
        internal List<UiFolder> SettingsFolders { get; } = [];

        /// <summary>
        /// The folder's pages in order. The automatic PDF leaves out the pages and top-level components in
        /// <c>excludeFromPdf</c>, and then summarizes every top-level <c>Subform</c> in the folder whatever its page.
        /// </summary>
        internal void AddFolder(UiFolder folder, RenderMode mode, SummaryOverrides? overrides)
        {
            if (!_seenFolders.Add((folder.Name, mode, overrides)))
            {
                return;
            }

            foreach (var pageName in folder.Order)
            {
                if (mode == RenderMode.Automatic && folder.ExcludedPages.Contains(pageName))
                {
                    continue;
                }

                if (folder.Pages.TryGetValue(pageName, out var page))
                {
                    AddPage(page, mode, overrides);
                }
            }

            if (mode != RenderMode.Automatic)
            {
                return;
            }

            foreach (var page in folder.Pages.Values)
            {
                foreach (var component in page.TopLevelComponents)
                {
                    if (component.Type == "Subform")
                    {
                        AddComponent(page, component, RenderMode.Summary, overrides: null);
                    }
                }
            }
        }

        internal void AddPage(UiPage page, RenderMode mode, SummaryOverrides? overrides)
        {
            if (
                page.Hidden
                || overrides?.HidesPage(page.Name) == true
                || !_seenPages.Add((page.Folder.Name, page.Name, mode, overrides))
            )
            {
                return;
            }

            if (!Pages.Contains(page))
            {
                Pages.Add(page);
            }

            var suppressed = page.Suppressed(mode, overrides);
            foreach (var component in page.Components)
            {
                if (!suppressed.Contains(component.Id))
                {
                    AddComponent(page, component, mode, overrides);
                }
            }
        }

        /// <summary>
        /// Adds a summarized component and what it shows inside it, without the children a legacy <c>Summary</c>
        /// leaves out with <c>excludedChildren</c>, and everything inside those.
        /// </summary>
        private void AddComponentWithChildren(
            UiPage page,
            UiComponent component,
            SummaryOverrides? overrides,
            bool legacy,
            List<string>? excludedChildren
        )
        {
            var suppressed = page.Suppressed(RenderMode.Summary, overrides);
            if (suppressed.Contains(component.Id))
            {
                return;
            }

            var descendants = page.Descendants(component);
            foreach (var excludedId in excludedChildren ?? [])
            {
                if (descendants.Contains(excludedId))
                {
                    suppressed.Add(excludedId);
                    suppressed.UnionWith(page.Descendants(page.ComponentsById[excludedId]));
                }
            }

            AddComponent(page, component, RenderMode.Summary, overrides, legacy);
            foreach (var childId in descendants)
            {
                if (!suppressed.Contains(childId) && page.ComponentsById.TryGetValue(childId, out var child))
                {
                    AddComponent(page, child, RenderMode.Summary, overrides, legacy);
                }
            }
        }

        /// <summary>Adds a component the PDF shows; <c>legacy</c> when a legacy <c>Summary</c> shows it.</summary>
        private void AddComponent(
            UiPage page,
            UiComponent component,
            RenderMode mode,
            SummaryOverrides? overrides,
            bool legacy = false
        )
        {
            var subformFolder =
                component.Type == "Subform"
                && component.Json.GetProperty("layoutSet") is { Type: NanoJsonType.String } layoutSet
                && folders.TryGetValue(layoutSet.GetString(), out var found)
                    ? found
                    : null;

            if (!_seen.TryGetValue((page.Folder.Name, page.Name, component.Id), out var shown))
            {
                shown = new ShownComponent(
                    page,
                    component.Id,
                    component.Type,
                    component.Json,
                    subformFolder?.DefaultDataType
                );
                _seen[(page.Folder.Name, page.Name, component.Id)] = shown;
                Components.Add(shown);
            }

            if (!_expanded.Add((page.Folder.Name, page.Name, component.Id, mode, overrides, legacy)))
            {
                return;
            }

            overrides?.Apply(component, page.Folder.DefaultDataType);
            switch (component.Type)
            {
                case "Summary2":
                    AddSummary2Target(
                        page,
                        component.Json.GetProperty("target"),
                        SummaryOverrides.Read(component.Json.GetProperty("overrides"), shown)
                    );
                    break;
                case "Summary":
                    if (component.Json.GetProperty("componentRef") is { Type: NanoJsonType.String } componentRef)
                    {
                        AddComponentById(
                            page.Folder,
                            componentRef.GetString(),
                            overrides: null,
                            legacy: true,
                            UiFolder.StringList(component.Json.GetProperty("excludedChildren"))
                        );
                    }
                    break;
                case "Subform":
                    // On a page, in a legacy Summary and in a Summary2 that asks for a table, a subform shows its table
                    // columns only. A Summary2's overrides also apply to the entries it shows.
                    var table = mode == RenderMode.Page || legacy || overrides?.Display(component) == "table";
                    shown.Views |= table ? SubformViews.Table : SubformViews.Entries;
                    if (subformFolder is not null && !table)
                    {
                        AddFolder(subformFolder, RenderMode.Summary, overrides);
                    }
                    break;
            }
        }

        private void AddSummary2Target(UiPage page, NanoJsonValue target, SummaryOverrides? overrides)
        {
            // Like the frontend: no target summarizes the whole folder, and a target with an id but no type a
            // component.
            var folder = page.Folder;
            string? type = null;
            string? id = null;
            if (target.Type == NanoJsonType.Object)
            {
                if (target.GetProperty("taskId") is { Type: NanoJsonType.String } taskId)
                {
                    if (!folders.TryGetValue(taskId.GetString(), out folder))
                    {
                        return;
                    }
                }

                type = target.GetProperty("type") is { Type: NanoJsonType.String } t ? t.GetString() : null;
                id = target.GetProperty("id") is { Type: NanoJsonType.String } i ? i.GetString() : null;
            }

            type ??= id is null ? "layoutSet" : "component";
            switch (type)
            {
                case "layoutSet":
                    AddFolder(folder, RenderMode.Summary, overrides);
                    break;
                case "page" when id is not null && folder.Pages.TryGetValue(id, out var targetPage):
                    AddPage(targetPage, RenderMode.Summary, overrides);
                    break;
                case "component" when id is not null:
                    AddComponentById(folder, id, overrides, legacy: false, excludedChildren: null);
                    break;
            }
        }

        private void AddComponentById(
            UiFolder folder,
            string id,
            SummaryOverrides? overrides,
            bool legacy,
            List<string>? excludedChildren
        )
        {
            foreach (var page in folder.Pages.Values)
            {
                if (page.ComponentsById.TryGetValue(id, out var component))
                {
                    AddComponentWithChildren(page, component, overrides, legacy, excludedChildren);
                    return;
                }
            }
        }
    }

    /// <summary>How the PDF renders a page.</summary>
    private enum RenderMode
    {
        /// <summary>As a form page: the <c>pdfLayoutName</c> page.</summary>
        Page,

        /// <summary>As the automatic PDF of a task.</summary>
        Automatic,

        /// <summary>As a summary, from a <c>Summary2</c>, a <c>Summary</c> or a subform.</summary>
        Summary,
    }

    /// <summary>
    /// The <c>overrides</c> of a <c>Summary2</c>. Like the frontend, the first entry for a component id, a component type
    /// or a page id counts, and a component's own entry wins over its type's. Compared by reference, since each
    /// Summary2 has its own.
    /// </summary>
    private sealed class SummaryOverrides
    {
        private readonly Dictionary<string, NanoJsonValue> _components = new(StringComparer.Ordinal);
        private readonly Dictionary<string, NanoJsonValue> _types = new(StringComparer.Ordinal);
        private readonly Dictionary<string, NanoJsonValue> _pages = new(StringComparer.Ordinal);
        private readonly ShownComponent _summary;

        private SummaryOverrides(ShownComponent summary) => _summary = summary;

        internal static SummaryOverrides? Read(NanoJsonValue overrides, ShownComponent summary)
        {
            if (overrides.Type != NanoJsonType.Array)
            {
                return null;
            }

            var result = new SummaryOverrides(summary);
            foreach (var entry in overrides.EnumerateArray())
            {
                if (entry.Type != NanoJsonType.Object)
                {
                    continue;
                }

                if (entry.GetProperty("componentId") is { Type: NanoJsonType.String } componentId)
                {
                    AddFirst(result._components, componentId.GetString(), entry);
                }
                else if (entry.GetProperty("componentType") is { Type: NanoJsonType.String } componentType)
                {
                    AddFirst(result._types, componentType.GetString(), entry);
                }
                else if (entry.GetProperty("pageId") is { Type: NanoJsonType.String } pageId)
                {
                    AddFirst(result._pages, pageId.GetString(), entry);
                }
            }

            return result._components.Count + result._types.Count + result._pages.Count == 0 ? null : result;
        }

        internal bool HidesComponent(UiComponent component) => IsTrue(Effective(component, "hidden"));

        /// <summary>
        /// Records on the <c>Summary2</c> the overrides that apply to <paramref name="component"/>, which renders
        /// them in <paramref name="dataType"/>. Like the frontend, its own entry wins over its type's, key by key.
        /// </summary>
        internal void Apply(UiComponent component, string? dataType)
        {
            var own = _components.TryGetValue(component.Id, out var entry) ? entry : default;
            var type = _types.TryGetValue(component.Type, out var typeEntry) ? typeEntry : default;
            var keys = new HashSet<string>(StringComparer.Ordinal) { "componentId", "componentType" };
            foreach (var source in new[] { own, type })
            {
                foreach (var property in source.EnumerateObject())
                {
                    if (keys.Add(property.Name))
                    {
                        _summary.AppliedOverrides.Add((property, dataType));
                    }
                }
            }
        }

        internal string? Display(UiComponent component) =>
            Effective(component, "display") is { Type: NanoJsonType.String } display ? display.GetString() : null;

        internal bool HidesPage(string page) =>
            _pages.TryGetValue(page, out var entry) && IsTrue(entry.GetProperty("hidden"));

        private NanoJsonValue Effective(UiComponent component, string property)
        {
            var own = _components.TryGetValue(component.Id, out var entry) ? entry.GetProperty(property) : default;
            return own.Type != NanoJsonType.Undefined ? own
                : _types.TryGetValue(component.Type, out var typeEntry) ? typeEntry.GetProperty(property)
                : default;
        }

        private static bool IsTrue(NanoJsonValue value) => value.Type == NanoJsonType.Boolean && value.GetBool();

        private static void AddFirst(Dictionary<string, NanoJsonValue> entries, string key, NanoJsonValue entry)
        {
            if (!entries.ContainsKey(key))
            {
                entries[key] = entry;
            }
        }
    }

    /// <summary>
    /// A component the PDF shows. For a subform, <c>EntryDataType</c> is the data type of its entries.
    /// </summary>
    private sealed record ShownComponent(
        UiPage Page,
        string Id,
        string Type,
        NanoJsonValue Component,
        string? EntryDataType
    )
    {
        /// <summary>
        /// For a <c>Summary2</c>, the override properties that apply to the components it shows, with the data type
        /// each component renders them in.
        /// </summary>
        internal List<(NanoJsonProperty Property, string? DataType)> AppliedOverrides { get; } = [];

        /// <summary>For a subform, whether the PDF shows its entries, its table, or both.</summary>
        internal SubformViews Views { get; set; }

        /// <summary>
        /// The component's properties the PDF renders: a subform's <c>entryDisplayName</c> only with its entries, and
        /// its <c>tableColumns</c> only with its table.
        /// </summary>
        internal IEnumerable<NanoJsonProperty> RenderedProperties() =>
            Component
                .EnumerateObject()
                .Where(property =>
                    Type != "Subform"
                    || property.Name switch
                    {
                        "entryDisplayName" => (Views & SubformViews.Entries) != 0,
                        "tableColumns" => (Views & SubformViews.Table) != 0,
                        _ => true,
                    }
                );
    }

    /// <summary>How the PDF shows a subform.</summary>
    [Flags]
    private enum SubformViews
    {
        None = 0,

        /// <summary>Each entry with its name and pages, as in a summary.</summary>
        Entries = 1,

        /// <summary>The table columns only, as on a page or with <c>display: "table"</c>.</summary>
        Table = 2,
    }

    private sealed record UiComponent(string Id, string Type, NanoJsonValue Json);

    /// <summary>A layout in a UI folder.</summary>
    private sealed class UiPage
    {
        private static readonly string[] _childProperties = ["children", "component"];

        // A summary shows nothing for these components, which have no summary of their own.
        private static readonly HashSet<string> _notInSummary = new(StringComparer.Ordinal)
        {
            "ActionButton",
            "AddToList",
            "Button",
            "ButtonGroup",
            "CustomButton",
            "InstantiationButton",
            "Link",
            "NavigationBar",
            "NavigationButtons",
            "PDFPreviewButton",
            "PrintButton",
            "SigningActions",
            "Summary",
            "Summary2",
        };

        internal UiPage(UiFolder folder, string name, AdditionalText file, NanoJsonValue data)
        {
            Folder = folder;
            Name = name;
            File = file;
            RelativePath = AdditionalFiles.LayoutPath(folder.Name, name);

            var components = new List<UiComponent>();
            var pageProperties = new List<NanoJsonValue>();
            foreach (var property in data.EnumerateObject())
            {
                if (property.Name != "layout")
                {
                    pageProperties.Add(property.Value);
                    continue;
                }

                if (property.Value.Type != NanoJsonType.Array)
                {
                    continue;
                }

                foreach (var item in property.Value.EnumerateArray())
                {
                    if (
                        item.Type == NanoJsonType.Object
                        && item.GetProperty("id") is { Type: NanoJsonType.String } id
                        && item.GetProperty("type") is { Type: NanoJsonType.String } type
                    )
                    {
                        components.Add(new UiComponent(id.GetString(), type.GetString(), item));
                    }
                }
            }

            Components = components;
            PageProperties = pageProperties;
            Hidden = data.GetProperty("hidden") is { Type: NanoJsonType.Boolean } hidden && hidden.GetBool();
            ComponentsById = new Dictionary<string, UiComponent>(StringComparer.Ordinal);
            foreach (var component in components)
            {
                ComponentsById[component.Id] = component;
            }

            var nested = new HashSet<string>(StringComparer.Ordinal);
            foreach (var component in components)
            {
                nested.UnionWith(Descendants(component));
            }

            TopLevelComponents = components.Where(component => !nested.Contains(component.Id)).ToList();
        }

        internal UiFolder Folder { get; }
        internal string Name { get; }
        internal AdditionalText File { get; }
        internal string RelativePath { get; }
        internal List<UiComponent> Components { get; }
        internal Dictionary<string, UiComponent> ComponentsById { get; }

        /// <summary>The components no other component on the page has as a child.</summary>
        internal List<UiComponent> TopLevelComponents { get; }

        /// <summary>The page's own settings, such as <c>hidden</c>, which hold expressions too.</summary>
        internal List<NanoJsonValue> PageProperties { get; }

        /// <summary>
        /// Whether the page is hidden with a plain <c>true</c>. The frontend then hides its components wherever they
        /// render, also in summaries.
        /// </summary>
        internal bool Hidden { get; }

        /// <summary>
        /// The components the PDF does not show, and everything inside them: all of them on a hidden page, those
        /// hidden with a plain <c>true</c>, by <paramref name="overrides"/> or by the folder's <c>components.excludeFromPdf</c>, which the frontend
        /// applies wherever a PDF renders the folder. A summary shows nothing for the components without a summary of
        /// their own. The automatic PDF renders every top-level component as a summary, except a <c>Summary2</c> of
        /// the same task, and leaves out subforms, which it renders on its own.
        /// </summary>
        internal HashSet<string> Suppressed(RenderMode mode, SummaryOverrides? overrides)
        {
            var suppressed = new HashSet<string>(StringComparer.Ordinal);
            var topLevel = new HashSet<string>(
                TopLevelComponents.Select(component => component.Id),
                StringComparer.Ordinal
            );
            foreach (var component in Components)
            {
                var hidden = component.Json.GetProperty("hidden");
                var isTopLevel = topLevel.Contains(component.Id);
                if (
                    Hidden
                    || hidden.Type == NanoJsonType.Boolean && hidden.GetBool()
                    || overrides?.HidesComponent(component) == true
                    || Folder.ExcludedComponents.Contains(component.Id)
                    || mode == RenderMode.Summary && _notInSummary.Contains(component.Type)
                    || mode == RenderMode.Automatic && !isTopLevel && _notInSummary.Contains(component.Type)
                    || mode == RenderMode.Automatic && isTopLevel && !InAutomaticPdf(component)
                )
                {
                    Suppress(suppressed, component);
                }
            }

            return suppressed;
        }

        private static bool InAutomaticPdf(UiComponent component)
        {
            if (component.Type == "Subform")
            {
                return false;
            }

            if (component.Type == "Summary2")
            {
                return component.Json.GetProperty("target") is { Type: NanoJsonType.Object } target
                    && target.GetProperty("taskId") is { Type: NanoJsonType.String };
            }

            var renderAsSummary = component.Json.GetProperty("renderAsSummary");
            return !_notInSummary.Contains(component.Type)
                && !(renderAsSummary.Type == NanoJsonType.Boolean && renderAsSummary.GetBool());
        }

        private void Suppress(HashSet<string> suppressed, UiComponent component)
        {
            suppressed.Add(component.Id);
            suppressed.UnionWith(Descendants(component));
        }

        /// <summary>
        /// The ids of the components inside <paramref name="component"/>, as its <c>children</c> lists (repeating
        /// groups prefix them with a page index, as in <c>0:field</c>) and grid cells name them.
        /// </summary>
        internal HashSet<string> Descendants(UiComponent component)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<UiComponent>();
            pending.Push(component);
            while (pending.Count > 0)
            {
                foreach (var childId in ChildIds(pending.Pop().Json, inChildList: false))
                {
                    if (ComponentsById.TryGetValue(childId, out var child) && result.Add(childId))
                    {
                        pending.Push(child);
                    }
                }
            }

            result.Remove(component.Id);
            return result;
        }

        private static IEnumerable<string> ChildIds(NanoJsonValue value, bool inChildList)
        {
            switch (value.Type)
            {
                case NanoJsonType.String when inChildList:
                    var id = value.GetString();
                    var colon = id.IndexOf(':');
                    yield return colon >= 0 ? id.Substring(colon + 1) : id;
                    break;
                case NanoJsonType.Array:
                    foreach (var item in value.EnumerateArray())
                    {
                        foreach (var childId in ChildIds(item, inChildList))
                        {
                            yield return childId;
                        }
                    }
                    break;
                case NanoJsonType.Object:
                    foreach (var property in value.EnumerateObject())
                    {
                        var isChildList = Array.IndexOf(_childProperties, property.Name) >= 0;
                        foreach (var childId in ChildIds(property.Value, isChildList))
                        {
                            yield return childId;
                        }
                    }
                    break;
            }
        }
    }

    /// <summary>A UI folder: <c>ui/{name}/Settings.json</c> and the layouts in <c>ui/{name}/layouts/</c>.</summary>
    private sealed class UiFolder
    {
        private const string LayoutsFolder = "/" + AppPaths.LayoutsFolderName + "/";
        private const string JsonSuffix = ".json";

        private UiFolder(string name, AdditionalText? settingsFile, NanoJsonValue settings)
        {
            Name = name;
            SettingsFile = settingsFile;
            var pages = settings.Type == NanoJsonType.Object ? settings.GetPropertyIgnoreCase("pages") : default;
            var components =
                settings.Type == NanoJsonType.Object ? settings.GetPropertyIgnoreCase("components") : default;

            DefaultDataType = NonBlank(
                settings.Type == NanoJsonType.Object ? settings.GetPropertyIgnoreCase("defaultDataType") : default
            );
            PdfLayoutName = NonBlank(
                pages.Type == NanoJsonType.Object ? pages.GetPropertyIgnoreCase("pdfLayoutName") : default
            );
            HideAppNameInPdf =
                pages.Type == NanoJsonType.Object
                && pages.GetPropertyIgnoreCase("hideAppNameInPdf") is { Type: not NanoJsonType.Null } hideAppName
                    ? hideAppName
                    : default;
            Order = ReadOrder(pages);
            ExcludedPages = new HashSet<string>(
                StringList(pages.Type == NanoJsonType.Object ? pages.GetPropertyIgnoreCase("excludeFromPdf") : default),
                StringComparer.Ordinal
            );
            ExcludedComponents = new HashSet<string>(
                StringList(
                    components.Type == NanoJsonType.Object
                        ? components.GetPropertyIgnoreCase("excludeFromPdf")
                        : default
                ),
                StringComparer.Ordinal
            );
        }

        internal string Name { get; }
        internal AdditionalText? SettingsFile { get; }
        internal NanoJsonValue HideAppNameInPdf { get; }
        internal string? DefaultDataType { get; }
        internal string? PdfLayoutName { get; }
        internal List<string> Order { get; }
        internal HashSet<string> ExcludedPages { get; }
        internal HashSet<string> ExcludedComponents { get; }
        internal Dictionary<string, UiPage> Pages { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The app's UI folders with the layouts that can be read. A folder whose Settings.json cannot be read still
        /// counts, without settings, so its pages are not shown in order.
        /// </summary>
        internal static Dictionary<string, UiFolder> LoadAll(
            ImmutableArray<AdditionalText> additionalFiles,
            string appRoot,
            CancellationToken token
        )
        {
            var folders = new Dictionary<string, UiFolder>(StringComparer.Ordinal);
            foreach (var entry in AdditionalFiles.FindUiFolders(additionalFiles, appRoot))
            {
                folders[entry.Key] = new UiFolder(entry.Key, entry.Value, TryParse(entry.Value, token));
            }

            var uiRoot = appRoot + AdditionalFiles.UiPrefix;
            foreach (var file in additionalFiles)
            {
                var path = AdditionalFiles.NormalizedPath(file);
                if (
                    !path.StartsWith(uiRoot, StringComparison.Ordinal)
                    || !path.EndsWith(JsonSuffix, StringComparison.Ordinal)
                )
                {
                    continue;
                }

                var relative = path.Substring(uiRoot.Length);
                var layouts = relative.IndexOf(LayoutsFolder, StringComparison.Ordinal);
                if (layouts <= 0)
                {
                    continue;
                }

                var folderName = relative.Substring(0, layouts);
                var pageName = relative.Substring(layouts + LayoutsFolder.Length);
                pageName = pageName.Substring(0, pageName.Length - JsonSuffix.Length);
                if (
                    folderName.IndexOf('/') >= 0
                    || pageName.IndexOf('/') >= 0
                    || !folders.TryGetValue(folderName, out var folder)
                    || TryParse(file, token) is not { Type: NanoJsonType.Object } layout
                    || layout.GetProperty("data") is not { Type: NanoJsonType.Object } data
                )
                {
                    continue;
                }

                folder.Pages[pageName] = new UiPage(folder, pageName, file, data);
            }

            foreach (var folder in folders.Values)
            {
                if (folder.Order.Count == 0)
                {
                    folder.Order.AddRange(folder.Pages.Keys.OrderBy(name => name, StringComparer.Ordinal));
                }
            }

            return folders;
        }

        internal static NanoJsonValue TryParse(AdditionalText file, CancellationToken token)
        {
            var content = file.GetText(token)?.ToString();
            if (content is null)
            {
                return default;
            }

            // Not disposed: the values a reader gives stay valid only as long as the reader does.
            return AppFileJson.CreateReader().TryRead(content, out var value, out _) ? value : default;
        }

        /// <summary><c>pages.order</c>, or else the orders of <c>pages.groups</c> one after the other.</summary>
        private static List<string> ReadOrder(NanoJsonValue pages)
        {
            if (pages.Type != NanoJsonType.Object)
            {
                return [];
            }

            if (pages.GetPropertyIgnoreCase("order") is { Type: NanoJsonType.Array } order)
            {
                return StringList(order);
            }

            return pages.GetPropertyIgnoreCase("groups") is { Type: NanoJsonType.Array } groups
                ? groups
                    .EnumerateArray()
                    .Where(group => group.Type == NanoJsonType.Object)
                    .SelectMany(group => StringList(group.GetPropertyIgnoreCase("order")))
                    .ToList()
                : [];
        }

        private static string? NonBlank(NanoJsonValue value) =>
            value.Type == NanoJsonType.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;

        internal static List<string> StringList(NanoJsonValue value) =>
            value.Type == NanoJsonType.Array
                ? value.EnumerateArray().Where(v => v.Type == NanoJsonType.String).Select(v => v.GetString()).ToList()
                : [];
    }
}
