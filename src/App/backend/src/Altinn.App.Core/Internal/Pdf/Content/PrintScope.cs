using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>A UI folder together with its data: a task's, or one entry of a subform.</summary>
internal sealed class PrintScope
{
    private readonly FolderLayouts _layouts;
    private readonly Dictionary<string, ComponentContext> _pages;
    private readonly ILookup<string, ComponentContext> _components;
    private readonly Dictionary<string, (BaseComponent Component, string ParentId)> _children = new(
        StringComparer.Ordinal
    );

    private PrintScope(
        string folder,
        DataElementIdentifier? entry,
        IInstanceDataAccessor data,
        LayoutSettings settings,
        FolderLayouts layouts,
        List<ComponentContext> pages
    )
    {
        Folder = folder;
        Entry = entry;
        Data = data;
        Settings = settings;
        PageOrder = settings.Pages?.Order ?? [.. settings.Pages?.Groups?.SelectMany(group => group.Order) ?? []];
        _layouts = layouts;
        _pages = pages.ToDictionary(page => page.Component?.PageId ?? "", StringComparer.Ordinal);
        _components = pages
            .SelectMany(page => page.Descendants)
            .ToLookup(context => context.Component?.Id ?? "", StringComparer.Ordinal);
        foreach (BaseComponent page in pages.Select(page => page.Component).OfType<BaseComponent>())
        {
            AddChildren(page);
        }

        void AddChildren(BaseComponent parent)
        {
            foreach (BaseComponent child in GetChildren(parent))
            {
                _children.TryAdd(child.Id, (child, parent.Id));
                AddChildren(child);
            }
        }
    }

    /// <summary>The UI folder, which has the task's ID unless it is a subform's.</summary>
    public string Folder { get; }

    /// <summary>The subform entry that is shown, or null when it is a task.</summary>
    public DataElementIdentifier? Entry { get; }

    public IInstanceDataAccessor Data { get; }

    public IReadOnlyCollection<ComponentContext> Pages => _pages.Values;

    /// <summary>
    /// The first page, from where texts that do not belong to a component find the form data. A task that only makes a PDF
    /// has just the PDF layout. Null when there are no pages or no data.
    /// </summary>
    public ComponentContext? Form =>
        PageOrder.Append(Settings.Pages?.PdfLayoutName ?? "").Select(FindPage).FirstOrDefault(page => page is not null);

    public LayoutSettings Settings { get; }

    /// <summary>The pages users go through, which a separate PDF layout is not one of.</summary>
    public IReadOnlyList<string> PageOrder { get; }

    /// <summary>The scope of the UI folder, or null when there is no such folder.</summary>
    /// <param name="folder">The task's or the subform's UI folder.</param>
    /// <param name="entry">The entry to show when the folder is a subform's, or null for a task's own data.</param>
    /// <param name="data">The data of the task that is shown.</param>
    /// <param name="resources">Where the folder's settings are.</param>
    /// <param name="layouts">Where its layouts are.</param>
    public static async Task<PrintScope?> Create(
        string folder,
        DataElementIdentifier? entry,
        IInstanceDataAccessor data,
        IAppResources resources,
        PrintLayouts layouts
    )
    {
        if (resources.GetLayoutSettingsForFolder(folder) is not { } settings || data.Layout is not { } model)
        {
            return null;
        }

        UiFolderComponent uiFolder = entry is null
            ? model.DefaultFolder
            : model.Folders.Single(candidate => candidate.Name == folder);
        // Without pages for the subforms, their entries are not read until one is opened with a scope of its own
        Dictionary<string, UiFolderComponent> folders = model.Folders.ToDictionary(
            candidate => candidate.Name,
            candidate => new UiFolderComponent([], candidate.Name, candidate.DefaultDataType)
        );
        FolderLayouts inFolder = layouts.Get(folder);

        // The model has only the pages users go through, but a PDF can show and refer to the others too: the PDF layout
        // itself, and pages that apps have only for the PDF
        HashSet<string> inModel = [.. uiFolder.Pages.Select(page => page.PageId)];
        IEnumerable<PageComponent> others = inFolder
            .Pages.Where(page => !inModel.Contains(page.Name))
            .Select(page => PageComponent.Parse(page.Value, page.Name, folder));
        List<ComponentContext> pages = [];
        if ((entry ?? model.GetDefaultDataElementId(data.Instance)) is { } dataElement)
        {
            foreach (PageComponent page in uiFolder.Pages.Concat(others))
            {
                pages.Add(await page.GetContextForPage(data, dataElement, rowIndexes: null, folders));
            }
        }

        if (entry is null)
        {
            data.GetLayoutEvaluatorState().UseComponentContexts([.. pages]);
        }

        return new PrintScope(folder, entry, data, settings, inFolder, pages);
    }

    /// <summary>Whether the app leaves the component out of PDFs, wherever the PDF would have shown it.</summary>
    public bool IsExcluded(BaseComponent component) =>
        Settings.Components?.ExcludeFromPdf?.Contains(component.Id) is true;

    public bool HasComponent(string componentId) => _layouts.HasComponent(componentId);

    public ComponentContext? FindPage(string pageId) => _pages.GetValueOrDefault(pageId);

    /// <summary>
    /// The component as seen from another one: a component in a repeating group is found from its own row, or from a
    /// row inside it. From outside the repeating group it is as in the layout, with its texts but no answer.
    /// </summary>
    public ComponentContext? FindComponent(string componentId, ComponentContext from)
    {
        ReadOnlySpan<int> row = from.RowIndices;
        foreach (ComponentContext candidate in _components[componentId])
        {
            if (row.StartsWith(candidate.RowIndices))
            {
                return candidate;
            }
        }

        if (
            !_children.TryGetValue(componentId, out (BaseComponent Component, string ParentId) child)
            || FindComponent(child.ParentId, from) is not { } parent
        )
        {
            return null;
        }

        ComponentContext? inParent = parent.ChildContexts.Find(context => context.Component?.Id == componentId);
        if (inParent is null)
        {
            inParent = CreateWithoutRow(child.Component, parent);
            inParent.Parent = parent;
        }

        return inParent;
    }

    private ComponentContext CreateWithoutRow(BaseComponent component, ComponentContext around) =>
        new(
            Data,
            component,
            around.RowIndices,
            around.DataElementIdentifier,
            [.. GetChildren(component).Select(child => CreateWithoutRow(child, around))]
        );

    private static IEnumerable<BaseComponent> GetChildren(BaseComponent component) =>
        component switch
        {
            PageComponent page => page.ChildComponents,
            ReferenceComponent { AllChildren: { } children } => children,
            _ => [],
        };

    /// <summary>The component's settings, read from its layout.</summary>
    public T GetSettings<T>(BaseComponent component)
        where T : class
    {
        try
        {
            return _layouts.GetSettings<T>(component);
        }
        catch (JsonException exception)
        {
            throw new ApplicationConfigException(
                $"Component '{component.Id}' has a setting that the PDF cannot read: {ComponentSettings.Describe(exception)}",
                exception
            );
        }
    }
}
