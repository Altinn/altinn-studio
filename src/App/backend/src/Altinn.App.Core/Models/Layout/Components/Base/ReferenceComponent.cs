using System.Collections.Immutable;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Immutable.Utils;

namespace Altinn.App.Core.Models.Layout.Components.Base;

/// <summary>
/// Utility class for components that references other components without any repeating logic, such as Grid, Accordion, or Tabs.
/// </summary>
public abstract class ReferenceComponent : BaseLayoutComponent
{
    /// <summary>
    /// Only components in this assembly can derive from <see cref="ReferenceComponent"/>.
    /// </summary>
    private protected ReferenceComponent() { }

    /// <summary>
    /// The components this component contains, in the order they are referenced in the layout.
    /// </summary>
    public required ImmutableArray<BaseLayoutComponent> Children
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc />
    public override async Task<ComponentContext> GetContext(
        IInstanceDataAccessor dataAccessor,
        DataElementIdentifier defaultDataElementIdentifier,
        int[]? rowIndexes,
        IReadOnlyDictionary<string, UiFolderComponent> layoutsLookup
    )
    {
        List<ComponentContext> childContexts = new(Children.Length);
        foreach (var child in Children)
        {
            childContexts.Add(
                await child.GetContext(dataAccessor, defaultDataElementIdentifier, rowIndexes, layoutsLookup)
            );
        }

        return new ComponentContext(dataAccessor, this, rowIndexes, defaultDataElementIdentifier, childContexts);
    }
}
