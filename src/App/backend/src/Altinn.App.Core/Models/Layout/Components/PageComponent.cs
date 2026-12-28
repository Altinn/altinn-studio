using System.Collections.Immutable;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Models.Layout.Components;

/// <summary>
/// Component like object to add Page as a group like object
/// </summary>
public sealed class PageComponent : BaseComponent
{
    /// <summary>
    /// Parser for PageComponent
    /// </summary>
    /// <remarks>
    /// Parsing runs in two passes. The first reads the type, id and claimed child ids of every component and checks
    /// that every child exists and has exactly one parent. The second builds each component once, children first,
    /// so a component is complete when it is created and never changes afterwards.
    /// </remarks>
    public static PageComponent Parse(JsonElement outerElement, string pageId, string layoutId)
    {
        if (outerElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Layout file must be an object.");
        }

        if (!outerElement.TryGetProperty("data", out var dataElement) || dataElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Layout file must have a \"data\" property of type object.");
        }

        if (
            !dataElement.TryGetProperty("layout", out JsonElement componentsElement)
            || componentsElement.ValueKind != JsonValueKind.Array
        )
        {
            throw new JsonException("PageComponent must have a \"layout\" property of type array.");
        }
        var hidden = ParseHiddenExpression(dataElement);

        // Pass 1: kind, id and claimed child ids of every component
        var nodes = new List<ComponentNode>(componentsElement.GetArrayLength());
        var nodeLookup = new Dictionary<string, ComponentNode>(StringComparer.Ordinal);
        foreach (var componentElement in componentsElement.EnumerateArray())
        {
            var index = nodes.Count;
            var id = WithLocation(pageId, layoutId, index, null, () => ReadId(componentElement));
            if (nodeLookup.TryGetValue(id, out var first))
            {
                throw LocatedException(
                    pageId,
                    layoutId,
                    index,
                    id,
                    $"the id is already used by the component at $.data.layout[{first.Index}].",
                    null
                );
            }
            var node = WithLocation(
                pageId,
                layoutId,
                index,
                id,
                () => ReadNode(componentElement, index, id, pageId, layoutId)
            );
            nodeLookup.Add(id, node);
            nodes.Add(node);
        }

        // Every child must exist and have exactly one parent
        var claimedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            foreach (var childId in node.ChildIds)
            {
                if (!nodeLookup.ContainsKey(childId))
                {
                    throw LocatedException(
                        pageId,
                        layoutId,
                        node,
                        $"Attempted to claim child with id \"{childId}\" to component \"{node.Id}\", but the componentId does not exist",
                        null
                    );
                }
                if (!claimedBy.TryAdd(childId, node.Id))
                {
                    var message =
                        claimedBy[childId] == node.Id
                            ? $"Component with id {childId} is claimed twice by {node.Id}."
                            : $"Attempted to claim child with id \"{childId}\" to component \"{node.Id}\", but it has already been claimed by \"{claimedBy[childId]}\".";
                    throw LocatedException(pageId, layoutId, node, message, null);
                }
            }
        }

        // Pass 2: build children before their parents
        var built = new Dictionary<string, BaseLayoutComponent>(StringComparer.Ordinal);
        var inProgress = new HashSet<string>(StringComparer.Ordinal);
        BaseLayoutComponent Resolve(ComponentNode node)
        {
            if (built.TryGetValue(node.Id, out var existing))
            {
                return existing;
            }
            if (!inProgress.Add(node.Id))
            {
                throw LocatedException(
                    pageId,
                    layoutId,
                    node,
                    $"Component \"{node.Id}\" contains itself through its children.",
                    null
                );
            }

            var children = ImmutableArray.CreateBuilder<BaseLayoutComponent>(node.ChildIds.Length);
            foreach (var childId in node.ChildIds)
            {
                children.Add(Resolve(nodeLookup[childId]));
            }
            var component = WithLocation(
                pageId,
                layoutId,
                node.Index,
                node.Id,
                () => node.Build(children.MoveToImmutable())
            );

            inProgress.Remove(node.Id);
            built.Add(node.Id, component);
            return component;
        }

        var allComponents = ImmutableArray.CreateBuilder<BaseLayoutComponent>(nodes.Count);
        foreach (var node in nodes)
        {
            allComponents.Add(Resolve(node));
        }

        return Create(pageId, layoutId, hidden, allComponents.MoveToImmutable());
    }

    /// <summary>
    /// Create a page from components that are already built. The page's direct children are the components that no
    /// other component on the page has as a child.
    /// </summary>
    internal static PageComponent Create(
        string pageId,
        string layoutId,
        Expression hidden,
        IReadOnlyList<BaseLayoutComponent> allComponents
    )
    {
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var component in allComponents)
        {
            if (component is not ReferenceComponent referenceComponent)
            {
                continue;
            }
            foreach (var child in referenceComponent.Children)
            {
                if (!parents.TryAdd(child.Id, component.Id))
                {
                    throw new ArgumentException(
                        $"Component \"{child.Id}\" on page \"{pageId}\" has two parents: \"{parents[child.Id]}\" and \"{component.Id}\"."
                    );
                }
            }
        }

        var all = allComponents.ToImmutableArray();
        var childComponents = all.Where(c => !parents.ContainsKey(c.Id)).ToImmutableArray();
        return new PageComponent()
        {
            // BaseComponent properties
            Id = pageId,
            PageId = pageId,
            LayoutId = layoutId,
            Type = "page",
            Required = Expression.False,
            ReadOnly = Expression.False,
            Hidden = hidden,
            RemoveWhenHidden = Expression.Undefined,
            DataModelBindings = ImmutableDictionary<string, ModelBinding>.Empty,
            TextResourceBindings = ImmutableDictionary<string, Expression>.Empty,
            // Custom properties
            // Preserve order but remove components that have a parent
            ChildComponents = childComponents,
            AllComponents = ImmutableArray<BaseComponent>.CastUp(all),
        };
    }

    /// <summary>
    /// A component read in the first pass: the ids of its children, and how to build it once they are built.
    /// </summary>
    private sealed record ComponentNode(
        int Index,
        string Id,
        ImmutableArray<string> ChildIds,
        Func<ImmutableArray<BaseLayoutComponent>, BaseLayoutComponent> Build
    );

    private static string ReadId(JsonElement componentElement)
    {
        if (componentElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Each component in the \"layout\" array must be an object.");
        }

        return ParseId(componentElement);
    }

    /// <summary>
    /// Read the type of a component and the settings that name its children, so they are read only once.
    /// </summary>
    private static ComponentNode ReadNode(
        JsonElement componentElement,
        int index,
        string id,
        string pageId,
        string layoutId
    )
    {
        var type = ParseType(componentElement);

        var maxCount =
            componentElement.TryGetProperty("maxCount", out JsonElement maxCountElement)
            && maxCountElement.ValueKind == JsonValueKind.Number
                ? maxCountElement.GetInt32()
                : 1;
        // ensure maxCount is positive
        if (maxCount < 0)
        {
            throw new JsonException($"Invalid maxCount={maxCount}, must be positive.");
        }

        switch (type.ToLowerInvariant())
        {
            case "group" when maxCount == 1:
            case "accordion":
                return Node(
                    ParseChildReferences(componentElement),
                    children => NonRepeatingGroupComponent.Parse(componentElement, pageId, layoutId, children)
                );
            case "group":
            case "repeatinggroup":
                var childLayout = RepeatingGroupComponent.ParseChildLayout(componentElement);
                return Node(
                    childLayout.ChildIds,
                    children =>
                        RepeatingGroupComponent.Parse(
                            componentElement,
                            pageId,
                            layoutId,
                            maxCount,
                            childLayout,
                            children
                        )
                );
            case "grid":
                var rows = GridComponent.ParseRows(componentElement);
                return Node(
                    GridComponent.GetComponentIds(rows),
                    children => GridComponent.Parse(componentElement, pageId, layoutId, rows, children)
                );
            case "tabs":
                var tabs = TabsComponent.ParseTabs(componentElement);
                return Node(
                    [.. tabs.SelectMany(t => t.Children)],
                    children => TabsComponent.Parse(componentElement, pageId, layoutId, tabs, children)
                );
            case "cards":
                var cards = CardsComponent.ParseCards(componentElement);
                return Node(
                    [.. cards.SelectMany(c => c.Children)],
                    children => CardsComponent.Parse(componentElement, pageId, layoutId, cards, children)
                );
            case "subform":
                return Leaf(() => SubFormComponent.Parse(componentElement, pageId, layoutId));
            case "likert":
                return Leaf(() => LikertComponent.Parse(componentElement, pageId, layoutId));
            case "map":
                return Leaf(() => MapComponent.Parse(componentElement, pageId, layoutId));
            case "checkboxes":
            case "radiobuttons":
            case "dropdown":
            case "multipleselect":
                return Leaf(() => OptionsComponent.Parse(componentElement, pageId, layoutId));
            default:
                return Leaf(() => UnknownComponent.Parse(componentElement, pageId, layoutId));
        }

        ComponentNode Node(
            ImmutableArray<string> childIds,
            Func<ImmutableArray<BaseLayoutComponent>, BaseLayoutComponent> build
        ) => new(index, id, childIds, build);

        ComponentNode Leaf(Func<BaseLayoutComponent> build) => new(index, id, [], _ => build());
    }

    /// <summary>
    /// Run a parsing step for one component and add where the component is to any error it throws.
    /// </summary>
    private static T WithLocation<T>(string pageId, string layoutId, int index, string? id, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException)
        {
            throw LocatedException(pageId, layoutId, index, id, e.Message, e);
        }
    }

    private static JsonException LocatedException(
        string pageId,
        string layoutId,
        ComponentNode node,
        string message,
        Exception? innerException
    ) => LocatedException(pageId, layoutId, node.Index, node.Id, message, innerException);

    private static JsonException LocatedException(
        string pageId,
        string layoutId,
        int index,
        string? id,
        string message,
        Exception? innerException
    )
    {
        var path = $"$.data.layout[{index}]";
        var component = id is null ? $"Component at {path}" : $"Component \"{id}\" at {path}";
        return new JsonException(
            $"{component} on page \"{pageId}\" in layout \"{layoutId}\": {message}",
            path,
            null,
            null,
            innerException
        );
    }

    /// <summary>
    /// A read-only collection of the components that are part of this page.
    /// </summary>
    public required ImmutableArray<BaseLayoutComponent> ChildComponents { get; init; }

    /// <summary>
    /// A read-only collection of all components associated with this page, including those that are referenced or claimed by other components.
    /// </summary>
    public required ImmutableArray<BaseComponent> AllComponents { get; init; }

    /// <summary>
    /// Get the context for this page component
    /// </summary>
    public async Task<ComponentContext> GetContextForPage(
        IInstanceDataAccessor dataAccessor,
        DataElementIdentifier defaultDataElementIdentifier,
        int[]? rowIndexes,
        IReadOnlyDictionary<string, UiFolderComponent> layoutsLookup
    )
    {
        List<ComponentContext> childContexts = [];
        foreach (var component in ChildComponents)
        {
            childContexts.Add(
                await component.GetContext(dataAccessor, defaultDataElementIdentifier, rowIndexes, layoutsLookup)
            );
        }

        return new ComponentContext(dataAccessor, this, rowIndexes, defaultDataElementIdentifier, childContexts);
    }
}
