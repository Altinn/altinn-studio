using Altinn.App.Analyzers.Metadata;
using Altinn.App.Analyzers.Process;
using Altinn.App.Analyzers.Utils;
using NanoJsonReader;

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
/// renders its subform UI folder the same way. Summary, Summary2 and Subform components add what they show.
/// Components hidden by an expression count, since the expression may show them.
/// </para>
/// </summary>
internal static class PdfContentAccessUtils
{
    internal const string PdfDataType = "ref-data-as-pdf";
    private const string IncludeAllAttachments = "include-all";
    private const string FromTaskAttachments = "from-task";
    private const string GlobalSettingsPath = "ui/Settings.json";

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

        var appRoot = PdfServiceTaskUtils.AppRoot(processFile);
        var folders = UiFolder.LoadAll(additionalFiles, appRoot, token);
        if (folders.Count == 0)
        {
            return;
        }

        var globalSettingsFile = additionalFiles.FirstOrDefault(file =>
            ProcessFile.NormalizedPath(file) == appRoot + GlobalSettingsPath
        );
        var globalHideAppName =
            globalSettingsFile is not null
            && UiFolder.TryParse(globalSettingsFile, token) is { Type: JsonType.Object } globalSettings
                ? globalSettings.GetPropertyIgnoreCase("hideAppNameInPdf")
                : null;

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
                    foreach (var dataTypeId in DataTypesShownBy(shown, dataTypes, pdfTaskId))
                    {
                        var action = dataTypes.Find(dataTypeId)?.ActionRequiredToRead;
                        if (action is null || string.Equals(action, pdfAction, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var anchor = shown.Component.GetProperty("id") ?? shown.Component;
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

                ReportAuthContext(
                    diagnostics,
                    reported,
                    pdfTaskId,
                    shown.Page.File,
                    shown.Page.RelativePath,
                    $"Component '{shown.Id}'",
                    shown.Component
                );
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
                if (folder.SettingsFile is { } settingsFile && folder.HideAppNameInPdf is { } hideAppName)
                {
                    ReportAuthContext(
                        diagnostics,
                        reported,
                        pdfTaskId,
                        settingsFile,
                        $"ui/{folder.Name}/Settings.json",
                        "hideAppNameInPdf",
                        hideAppName
                    );
                }
            }

            // A folder without its own hideAppNameInPdf uses the one in ui/Settings.json.
            if (
                globalSettingsFile is not null
                && globalHideAppName is not null
                && content.SettingsFolders.TrueForAll(folder => folder.HideAppNameInPdf is null)
            )
            {
                ReportAuthContext(
                    diagnostics,
                    reported,
                    pdfTaskId,
                    globalSettingsFile,
                    GlobalSettingsPath,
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
        JsonValue value
    )
    {
        foreach (var expression in FindExpressions(value, "authContext"))
        {
            if (!reported.Add((file.Path, expression.Start)))
            {
                continue;
            }

            var key = expression.GetArrayValues().Skip(1).FirstOrDefault() is { Type: JsonType.String } argument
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
                content.AddPage(pdfLayout, applyPdfExclusions: false);
            }
            else if (ownFolder?.PdfLayoutName is null)
            {
                foreach (var taskId in pdfTask.AutoPdfTaskIds)
                {
                    if (taskId != pdfTask.Id && folders.TryGetValue(taskId, out var folder))
                    {
                        content.AddFolder(folder, applyPdfExclusions: true);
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
                content.AddPage(page, applyPdfExclusions: false);
            }
            else
            {
                content.AddFolder(folder, applyPdfExclusions: true);
            }

            yield return (id, content);
        }
    }

    /// <summary>
    /// The data types a component shows data from: the data types of its data model bindings and
    /// <c>dataModel</c> expressions, where a binding or expression without one reads the UI folder's
    /// <c>defaultDataType</c>, and the data types of the attachments it lists.
    /// </summary>
    private static IEnumerable<string> DataTypesShownBy(
        ShownComponent shown,
        MetadataDataTypes dataTypes,
        string pdfTaskId
    )
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var defaultDataType = shown.Page.Folder.DefaultDataType;

        if (shown.Component.GetProperty("dataModelBindings") is { Type: JsonType.Object } bindings)
        {
            foreach (var binding in bindings.GetObjectValues())
            {
                if (binding.Value.Type == JsonType.String && defaultDataType is not null)
                {
                    result.Add(defaultDataType);
                }
                else if (binding.Value.Type == JsonType.Object)
                {
                    if (binding.Value.GetProperty("dataType") is { Type: JsonType.String } dataType)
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

        foreach (var expression in FindExpressions(shown.Component, "dataModel"))
        {
            var arguments = expression.GetArrayValues().ToList();
            if (arguments.Count >= 3 && arguments[2].Type == JsonType.String)
            {
                result.Add(arguments[2].GetString());
            }
            else if (defaultDataType is not null)
            {
                result.Add(defaultDataType);
            }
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
    /// The data types whose attachments an <c>AttachmentList</c> lists, like the frontend: not data types with
    /// <c>appLogic</c>, <c>app:owned</c> data or PDFs. No <c>dataTypeIds</c> or <c>include-all</c> lists all of them,
    /// and <c>from-task</c> those whose <c>taskIds</c> include the task the PDF is created in.
    /// </summary>
    private static IEnumerable<string> AttachmentListDataTypes(
        JsonValue component,
        MetadataDataTypes dataTypes,
        string pdfTaskId
    )
    {
        var selectors = component.GetProperty("dataTypeIds") is { Type: JsonType.Array } dataTypeIds
            ? dataTypeIds
                .GetArrayValues()
                .Where(value => value.Type == JsonType.String)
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
                || (fromTask && dataType.TaskIds?.Exists(taskId => taskId.Value == pdfTaskId) == true)
            )
            {
                yield return dataType.Id;
            }
        }
    }

    /// <summary>The expressions in <paramref name="value"/> that call <paramref name="function"/>.</summary>
    private static IEnumerable<JsonValue> FindExpressions(JsonValue value, string function)
    {
        if (value.Type == JsonType.Array)
        {
            var items = value.GetArrayValues().ToList();
            if (items.Count > 0 && items[0].Type == JsonType.String && items[0].GetString() == function)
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
        else if (value.Type == JsonType.Object)
        {
            foreach (var property in value.GetObjectValues())
            {
                foreach (var found in FindExpressions(property.Value, function))
                {
                    yield return found;
                }
            }
        }
    }

    /// <summary>The pages and components one PDF shows.</summary>
    private sealed class PdfContent(Dictionary<string, UiFolder> folders)
    {
        private readonly HashSet<(string Folder, string Page, string Id)> _seen = [];
        private readonly HashSet<(string Folder, string Page, bool ApplyPdfExclusions)> _seenPages = [];
        private readonly HashSet<string> _seenFolders = new(StringComparer.Ordinal);

        internal List<ShownComponent> Components { get; } = [];
        internal List<UiPage> Pages { get; } = [];

        /// <summary>
        /// The UI folders whose Settings.json the PDF reads <c>hideAppNameInPdf</c> from: the PDF task's own folder,
        /// or the subform folder of a <c>subformPdf</c> task.
        /// </summary>
        internal List<UiFolder> SettingsFolders { get; } = [];

        /// <summary>The folder's pages in order, as the automatic PDF and a Summary2 of a whole folder show them.</summary>
        internal void AddFolder(UiFolder folder, bool applyPdfExclusions)
        {
            if (!_seenFolders.Add(folder.Name + (applyPdfExclusions ? "|pdf" : "")))
            {
                return;
            }

            foreach (var pageName in folder.Order)
            {
                if (applyPdfExclusions && folder.ExcludedPages.Contains(pageName))
                {
                    continue;
                }

                if (folder.Pages.TryGetValue(pageName, out var page))
                {
                    AddPage(page, applyPdfExclusions);
                }
            }
        }

        internal void AddPage(UiPage page, bool applyPdfExclusions)
        {
            // A page the automatic PDF shows without its excludeFromPdf components can still be summarized whole.
            if (!_seenPages.Add((page.Folder.Name, page.Name, applyPdfExclusions)))
            {
                return;
            }

            if (!Pages.Contains(page))
            {
                Pages.Add(page);
            }

            var excluded = applyPdfExclusions ? page.Folder.ExcludedComponents : null;
            var suppressed = page.Suppressed(excluded);
            foreach (var component in page.Components)
            {
                if (!suppressed.Contains(component.Id))
                {
                    AddComponent(page, component);
                }
            }
        }

        private void AddComponentWithChildren(UiPage page, UiComponent component)
        {
            var suppressed = page.Suppressed(null);
            if (suppressed.Contains(component.Id))
            {
                return;
            }

            AddComponent(page, component);
            foreach (var childId in page.Descendants(component))
            {
                if (!suppressed.Contains(childId) && page.ComponentsById.TryGetValue(childId, out var child))
                {
                    AddComponent(page, child);
                }
            }
        }

        private void AddComponent(UiPage page, UiComponent component)
        {
            if (!_seen.Add((page.Folder.Name, page.Name, component.Id)))
            {
                return;
            }

            Components.Add(new ShownComponent(page, component.Id, component.Type, component.Json));
            switch (component.Type)
            {
                case "Summary2":
                    AddSummary2Target(page, component.Json.GetProperty("target"));
                    break;
                case "Summary":
                    if (component.Json.GetProperty("componentRef") is { Type: JsonType.String } componentRef)
                    {
                        AddComponentById(page.Folder, componentRef.GetString());
                    }
                    break;
                case "Subform":
                    if (
                        component.Json.GetProperty("layoutSet") is { Type: JsonType.String } subform
                        && folders.TryGetValue(subform.GetString(), out var subformFolder)
                    )
                    {
                        AddFolder(subformFolder, applyPdfExclusions: false);
                    }
                    break;
            }
        }

        private void AddSummary2Target(UiPage page, JsonValue? target)
        {
            // Like the frontend: no target summarizes the whole folder, and a target with an id but no type a
            // component.
            var folder = page.Folder;
            string? type = null;
            string? id = null;
            if (target?.Type == JsonType.Object)
            {
                if (target.GetProperty("taskId") is { Type: JsonType.String } taskId)
                {
                    if (!folders.TryGetValue(taskId.GetString(), out folder))
                    {
                        return;
                    }
                }

                type = target.GetProperty("type") is { Type: JsonType.String } t ? t.GetString() : null;
                id = target.GetProperty("id") is { Type: JsonType.String } i ? i.GetString() : null;
            }

            type ??= id is null ? "layoutSet" : "component";
            switch (type)
            {
                case "layoutSet":
                    AddFolder(folder, applyPdfExclusions: false);
                    break;
                case "page" when id is not null && folder.Pages.TryGetValue(id, out var targetPage):
                    AddPage(targetPage, applyPdfExclusions: false);
                    break;
                case "component" when id is not null:
                    AddComponentById(folder, id);
                    break;
            }
        }

        private void AddComponentById(UiFolder folder, string id)
        {
            foreach (var page in folder.Pages.Values)
            {
                if (page.ComponentsById.TryGetValue(id, out var component))
                {
                    AddComponentWithChildren(page, component);
                    return;
                }
            }
        }
    }

    private sealed record ShownComponent(UiPage Page, string Id, string Type, JsonValue Component);

    private sealed record UiComponent(string Id, string Type, JsonValue Json);

    /// <summary>A layout in a UI folder.</summary>
    private sealed class UiPage
    {
        private static readonly string[] _childProperties = ["children", "component"];

        internal UiPage(UiFolder folder, string name, AdditionalText file, JsonValue data)
        {
            Folder = folder;
            Name = name;
            File = file;
            RelativePath = $"ui/{folder.Name}/layouts/{name}.json";

            var components = new List<UiComponent>();
            var pageProperties = new List<JsonValue>();
            foreach (var property in data.GetObjectValues())
            {
                if (property.Key != "layout")
                {
                    pageProperties.Add(property.Value);
                    continue;
                }

                if (property.Value.Type != JsonType.Array)
                {
                    continue;
                }

                foreach (var item in property.Value.GetArrayValues())
                {
                    if (
                        item.Type == JsonType.Object
                        && item.GetProperty("id") is { Type: JsonType.String } id
                        && item.GetProperty("type") is { Type: JsonType.String } type
                    )
                    {
                        components.Add(new UiComponent(id.GetString(), type.GetString(), item));
                    }
                }
            }

            Components = components;
            PageProperties = pageProperties;
            ComponentsById = new Dictionary<string, UiComponent>(StringComparer.Ordinal);
            foreach (var component in components)
            {
                ComponentsById[component.Id] = component;
            }
        }

        internal UiFolder Folder { get; }
        internal string Name { get; }
        internal AdditionalText File { get; }
        internal string RelativePath { get; }
        internal List<UiComponent> Components { get; }
        internal Dictionary<string, UiComponent> ComponentsById { get; }

        /// <summary>The page's own settings, such as <c>hidden</c>, which hold expressions too.</summary>
        internal List<JsonValue> PageProperties { get; }

        /// <summary>
        /// The components the PDF does not show: those hidden with a plain <c>true</c>, those in
        /// <paramref name="excluded"/>, and everything inside them.
        /// </summary>
        internal HashSet<string> Suppressed(HashSet<string>? excluded)
        {
            var suppressed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var component in Components)
            {
                var hidden = component.Json.GetProperty("hidden");
                if (hidden?.Type == JsonType.Boolean && hidden.GetBool() || excluded?.Contains(component.Id) == true)
                {
                    suppressed.Add(component.Id);
                    suppressed.UnionWith(Descendants(component));
                }
            }

            return suppressed;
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

        private static IEnumerable<string> ChildIds(JsonValue value, bool inChildList)
        {
            switch (value.Type)
            {
                case JsonType.String when inChildList:
                    var id = value.GetString();
                    var colon = id.IndexOf(':');
                    yield return colon >= 0 ? id.Substring(colon + 1) : id;
                    break;
                case JsonType.Array:
                    foreach (var item in value.GetArrayValues())
                    {
                        foreach (var childId in ChildIds(item, inChildList))
                        {
                            yield return childId;
                        }
                    }
                    break;
                case JsonType.Object:
                    foreach (var property in value.GetObjectValues())
                    {
                        var isChildList = Array.IndexOf(_childProperties, property.Key) >= 0;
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
        private const string LayoutsFolder = "/layouts/";
        private const string JsonSuffix = ".json";

        private UiFolder(string name, AdditionalText? settingsFile, JsonValue? settings)
        {
            Name = name;
            SettingsFile = settingsFile;
            var pages = settings?.Type == JsonType.Object ? settings.GetPropertyIgnoreCase("pages") : null;
            var components = settings?.Type == JsonType.Object ? settings.GetPropertyIgnoreCase("components") : null;

            DefaultDataType = NonBlank(
                settings?.Type == JsonType.Object ? settings.GetPropertyIgnoreCase("defaultDataType") : null
            );
            PdfLayoutName = NonBlank(
                pages?.Type == JsonType.Object ? pages.GetPropertyIgnoreCase("pdfLayoutName") : null
            );
            HideAppNameInPdf = pages?.Type == JsonType.Object ? pages.GetPropertyIgnoreCase("hideAppNameInPdf") : null;
            Order = StringList(pages?.Type == JsonType.Object ? pages.GetPropertyIgnoreCase("order") : null);
            ExcludedPages = new HashSet<string>(
                StringList(pages?.Type == JsonType.Object ? pages.GetPropertyIgnoreCase("excludeFromPdf") : null),
                StringComparer.Ordinal
            );
            ExcludedComponents = new HashSet<string>(
                StringList(
                    components?.Type == JsonType.Object ? components.GetPropertyIgnoreCase("excludeFromPdf") : null
                ),
                StringComparer.Ordinal
            );
        }

        internal string Name { get; }
        internal AdditionalText? SettingsFile { get; }
        internal JsonValue? HideAppNameInPdf { get; }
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
            foreach (var entry in PdfServiceTaskUtils.FindUiFolders(additionalFiles, appRoot))
            {
                folders[entry.Key] = new UiFolder(entry.Key, entry.Value, TryParse(entry.Value, token));
            }

            var uiRoot = appRoot + "ui/";
            foreach (var file in additionalFiles)
            {
                var path = ProcessFile.NormalizedPath(file);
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
                    || TryParse(file, token) is not { Type: JsonType.Object } layout
                    || layout.GetProperty("data") is not { Type: JsonType.Object } data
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

        internal static JsonValue? TryParse(AdditionalText file, CancellationToken token)
        {
            var content = file.GetText(token)?.ToString();
            if (content is null)
            {
                return null;
            }

            // The reader parses lazily and reports a syntax error only where it reads, so walk the whole document.
            try
            {
                var value = JsonValue.Parse(content);
                _ = value.End;
                return value;
            }
            catch (NanoJsonException)
            {
                return null;
            }
        }

        private static string? NonBlank(JsonValue? value) =>
            value?.Type == JsonType.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

        private static List<string> StringList(JsonValue? value) =>
            value?.Type == JsonType.Array
                ? value.GetArrayValues().Where(v => v.Type == JsonType.String).Select(v => v.GetString()).ToList()
                : [];
    }
}
