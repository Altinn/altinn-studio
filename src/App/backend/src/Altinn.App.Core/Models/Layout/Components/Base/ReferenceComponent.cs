using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Models.Layout.Components.Base;

/// <summary>
/// Utility class for components that references other components without any repeating logic, such as Grid, Accordion, or Tabs.
/// </summary>
public abstract class ReferenceComponent : BaseLayoutComponent
{
    /// <summary>
    /// Collection of IDs for children that should be claimed.
    /// </summary>
    public required IReadOnlyCollection<string> ChildReferences { get; init; }

    private Dictionary<string, BaseLayoutComponent>? _claimedChildrenLookup;

    // used for some tests to ensure hierarchy is correct
    internal IEnumerable<BaseComponent>? AllChildren => _claimedChildrenLookup?.Values;

    /// <inheritdoc />
    public override void ClaimChildren(
        Dictionary<string, BaseLayoutComponent> unclaimedComponents,
        Dictionary<string, string> claimedComponents
    )
    {
        var components = new Dictionary<string, BaseLayoutComponent>();
        foreach (var componentId in ChildReferences)
        {
            // As users see the form, a component is where it is mentioned first, and one that does not exist is nowhere
            if (unclaimedComponents.Remove(componentId, out var component))
            {
                claimedComponents[componentId] = Id;
                components.Add(componentId, component);
            }
        }

        _claimedChildrenLookup = components;
    }

    /// <summary>
    /// Gets the contexts of the children with the given ids, for those that this component has claimed.
    /// </summary>
    private protected async Task<List<ComponentContext>> GetClaimedChildContexts(
        IEnumerable<string> componentIds,
        IInstanceDataAccessor dataAccessor,
        DataElementIdentifier defaultDataElementIdentifier,
        int[]? rowIndexes,
        Dictionary<string, UiFolderComponent> layoutsLookup
    )
    {
        if (_claimedChildrenLookup is null)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} inherits from {nameof(ReferenceComponent)} and must have {nameof(ClaimChildren)} called before generating contexts."
            );
        }

        List<ComponentContext> contexts = [];
        foreach (var componentId in componentIds)
        {
            if (_claimedChildrenLookup.TryGetValue(componentId, out var component))
            {
                contexts.Add(
                    await component.GetContext(dataAccessor, defaultDataElementIdentifier, rowIndexes, layoutsLookup)
                );
            }
        }

        return contexts;
    }

    /// <inheritdoc />
    public override async Task<ComponentContext> GetContext(
        IInstanceDataAccessor dataAccessor,
        DataElementIdentifier defaultDataElementIdentifier,
        int[]? rowIndexes,
        Dictionary<string, UiFolderComponent> layoutsLookup
    )
    {
        if (ChildReferences is null)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} inherits from {nameof(ReferenceComponent)} and must initialize {nameof(ChildReferences)} in its constructor."
            );
        }

        var childContexts = await GetClaimedChildContexts(
            ChildReferences,
            dataAccessor,
            defaultDataElementIdentifier,
            rowIndexes,
            layoutsLookup
        );
        return new ComponentContext(dataAccessor, this, rowIndexes, defaultDataElementIdentifier, childContexts);
    }
}
