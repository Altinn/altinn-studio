using System.Collections.Frozen;
using System.Collections.Immutable;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Layout;

/// <summary>
/// Wrapper class for a single subfolder in App/ui/
/// </summary>
public sealed class UiFolderComponent
{
    private readonly FrozenDictionary<string, PageComponent> _pagesLookup;

    // An ImmutableArray, boxed once here rather than on every read of Pages
    private readonly IReadOnlyList<PageComponent> _pages;

    /// <summary>
    /// Create a new instance representing a single subfolder in App/ui/ (formerly called a layout-set)
    /// </summary>
    /// <param name="pages">The pages of the folder, in order</param>
    /// <param name="id">Name of the folder</param>
    /// <param name="defaultDataTypeId">Id of the data type the pages are bound to by default</param>
    public UiFolderComponent(IEnumerable<PageComponent> pages, string id, string defaultDataTypeId)
    {
        var pagesArray = pages.ToImmutableArray();
        _pages = pagesArray;
        _pagesLookup = pagesArray.ToDictionary(p => p.PageId).ToFrozenDictionary();
        ComponentsById = FindComponents(pagesArray);
        RepeatingGroupBindings = FindRepeatingGroupBindings(pagesArray);
        Name = id;
        DefaultDataTypeId = defaultDataTypeId;
    }

    /// <summary>
    /// Name of the folder
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Id of the data type associated with these pages
    /// </summary>
    public string DefaultDataTypeId { get; }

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
    /// The pages/layouts in the folder, in order
    /// </summary>
    public IReadOnlyList<PageComponent> Pages => _pages;

    /// <summary>
    /// Get the <see cref="DataElementIdentifier"/> of the <see cref="DataElement"/> that is default for this layout
    /// </summary>
    public DataElementIdentifier? GetDefaultDataElementId(Instance instance)
    {
        var dataElement = instance.Data.Find(d => d.DataType == DefaultDataTypeId);
        if (dataElement is null)
        {
            return null;
        }
        return (DataElementIdentifier?)dataElement;
    }

    /// <summary>
    /// The components on the pages of the folder, by id
    /// </summary>
    internal FrozenDictionary<string, BaseComponent> ComponentsById { get; }

    /// <summary>
    /// The bindings of the repeating groups each component is in, from the outermost, by component id. A component in
    /// rowsBefore or rowsAfter of a group is not in a row of it.
    /// </summary>
    internal FrozenDictionary<string, ImmutableArray<ModelBinding>> RepeatingGroupBindings { get; }

    private static FrozenDictionary<string, BaseComponent> FindComponents(ImmutableArray<PageComponent> pages)
    {
        Dictionary<string, BaseComponent> components = new(StringComparer.Ordinal);
        foreach (var component in pages.SelectMany(page => page.AllComponents))
        {
            components.TryAdd(component.Id, component);
        }

        return components.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, ImmutableArray<ModelBinding>> FindRepeatingGroupBindings(
        ImmutableArray<PageComponent> pages
    )
    {
        Dictionary<string, ImmutableArray<ModelBinding>> bindings = new(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            foreach (var component in page.ChildComponents)
            {
                Add(component, []);
            }
        }

        return bindings.ToFrozenDictionary(StringComparer.Ordinal);

        void Add(BaseComponent component, ImmutableArray<ModelBinding> groupBindings)
        {
            bindings.TryAdd(component.Id, groupBindings);
            switch (component)
            {
                case RepeatingGroupComponent repeatingGroup:
                    // Only the repeating children have a row. Children in rowsBefore and rowsAfter are shown once.
                    var rowBindings = groupBindings.Add(repeatingGroup.GroupModelBinding);
                    foreach (var child in repeatingGroup.BeforeChildren)
                    {
                        Add(child, groupBindings);
                    }
                    foreach (var child in repeatingGroup.RepeatingChildren)
                    {
                        Add(child, rowBindings);
                    }
                    foreach (var child in repeatingGroup.AfterChildren)
                    {
                        Add(child, groupBindings);
                    }
                    break;
                case ReferenceComponent reference:
                    foreach (var child in reference.Children)
                    {
                        Add(child, groupBindings);
                    }
                    break;
            }
        }
    }
}
