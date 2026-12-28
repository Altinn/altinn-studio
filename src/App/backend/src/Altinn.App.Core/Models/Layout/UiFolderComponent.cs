using System.Text.Json;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Layout;

/// <summary>
/// Wrapper class for a single subfolder in App/ui/
/// </summary>
public sealed class UiFolderComponent
{
    private readonly Dictionary<string, PageComponent> _pagesLookup;
    private readonly List<PageComponent> _pages;

    /// <summary>
    /// Create a new instance representing a single subfolder in App/ui/ (formerly called a layout-set)
    /// </summary>
    public UiFolderComponent(List<PageComponent> pages, string id, DataType defaultDataType)
    {
        _pages = pages;
        _pagesLookup = pages.ToDictionary(p => p.PageId);
        Name = id;
        DefaultDataType = defaultDataType;
    }

    internal UiFolderComponent(
        IReadOnlyDictionary<string, JsonElement> layouts,
        string folderName,
        DataType defaultDataType
    )
    {
        _pages = layouts.Select(kvp => PageComponent.Parse(kvp.Value, kvp.Key, folderName)).ToList();
        _pagesLookup = _pages.ToDictionary(p => p.PageId);
        Name = folderName;
        DefaultDataType = defaultDataType;
    }

    /// <summary>
    /// Name of the folder
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The data type associated with these pages
    /// </summary>
    public DataType DefaultDataType { get; }

    /// <summary>
    /// Get a single page/layout by name
    /// </summary>
    public PageComponent GetPage(string pageName)
    {
        if (!_pagesLookup.TryGetValue(pageName, out var page))
        {
            throw new ArgumentException($"Unknown page name {pageName}");
        }
        return page;
    }

    /// <summary>
    /// Enumerate over all the pages/layouts in the folder
    /// </summary>
    public IEnumerable<PageComponent> Pages => _pages;

    /// <summary>
    /// Get the <see cref="DataElementIdentifier"/> of the <see cref="DataElement"/> that is default for this layout
    /// </summary>
    public DataElementIdentifier? GetDefaultDataElementId(Instance instance)
    {
        var dataType = DefaultDataType.Id;
        var dataElement = instance.Data.Find(d => d.DataType == dataType);
        if (dataElement is null)
        {
            return null;
        }
        return (DataElementIdentifier?)dataElement;
    }

    private Dictionary<string, BaseComponent>? _componentsById;

    /// <summary>
    /// The components on the pages of the folder, by id
    /// </summary>
    internal IReadOnlyDictionary<string, BaseComponent> ComponentsById =>
        // Not thread safe, but computing it twice gives the same result
        _componentsById ??= FindComponents(this);

    private static Dictionary<string, BaseComponent> FindComponents(UiFolderComponent folder)
    {
        Dictionary<string, BaseComponent> components = new(StringComparer.Ordinal);
        foreach (var component in folder.Pages.SelectMany(page => page.AllComponents))
        {
            components.TryAdd(component.Id, component);
        }

        return components;
    }

    private Dictionary<string, ModelBinding[]>? _repeatingGroupBindings;

    /// <summary>
    /// The bindings of the repeating groups each component is in, from the outermost, by component id. A component in
    /// rowsBefore or rowsAfter of a group is not in a row of it.
    /// </summary>
    internal IReadOnlyDictionary<string, ModelBinding[]> RepeatingGroupBindings =>
        // Not thread safe, but computing it twice gives the same result
        _repeatingGroupBindings ??= FindRepeatingGroupBindings(this);

    private static Dictionary<string, ModelBinding[]> FindRepeatingGroupBindings(UiFolderComponent folder)
    {
        Dictionary<string, ModelBinding[]> bindings = new(StringComparer.Ordinal);
        foreach (var page in folder.Pages)
        {
            foreach (var component in page.ChildComponents)
            {
                Add(component, []);
            }
        }

        return bindings;

        void Add(BaseComponent component, ModelBinding[] groupBindings)
        {
            bindings.TryAdd(component.Id, groupBindings);
            if (component is not ReferenceComponent { AllChildren: { } children })
            {
                return;
            }

            foreach (var child in children)
            {
                // Only the repeating children have a row. Children in rowsBefore and rowsAfter are shown once.
                ModelBinding[] childGroupBindings =
                    component is RepeatingGroupComponent repeatingGroup
                    && repeatingGroup.RepeatingChildReferences.Contains(child.Id)
                        ? [.. groupBindings, repeatingGroup.GroupModelBinding]
                        : groupBindings;
                Add(child, childGroupBindings);
            }
        }
    }
}
