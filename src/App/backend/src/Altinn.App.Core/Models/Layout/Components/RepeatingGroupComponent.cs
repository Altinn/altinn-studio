using System.Collections.Immutable;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Immutable.Utils;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Models.Layout.Components;

/// <summary>
/// Component specialization for repeating groups with maxCount > 1
/// </summary>
public sealed class RepeatingGroupComponent : ReferenceComponent
{
    /// <summary>
    /// The rows before and after the repeating rows, and the ids of the repeating children
    /// </summary>
    internal sealed record ChildLayout(
        ImmutableArray<GridComponent.GridRowConfig> RowsBefore,
        ImmutableArray<string> RepeatingIds,
        ImmutableArray<GridComponent.GridRowConfig> RowsAfter
    )
    {
        /// <summary>
        /// The ids of the components in the cells of <see cref="RowsBefore"/>
        /// </summary>
        public ImmutableArray<string> BeforeIds { get; } = GridComponent.GetComponentIds(RowsBefore);

        /// <summary>
        /// The ids of the components in the cells of <see cref="RowsAfter"/>
        /// </summary>
        public ImmutableArray<string> AfterIds { get; } = GridComponent.GetComponentIds(RowsAfter);

        /// <summary>
        /// The ids of all the children: rows before, repeating children, rows after.
        /// </summary>
        public ImmutableArray<string> ChildIds => [.. BeforeIds, .. RepeatingIds, .. AfterIds];
    }

    /// <summary>
    /// Parse "rowsBefore", "children" and "rowsAfter", which name the children of the group.
    /// </summary>
    internal static ChildLayout ParseChildLayout(JsonElement componentElement) =>
        new(
            ParseGridConfig("rowsBefore", componentElement),
            ParseChildReferences(componentElement),
            ParseGridConfig("rowsAfter", componentElement)
        );

    /// <summary>
    /// Parser for RepeatingGroupComponent
    /// </summary>
    /// <param name="componentElement">The component in the layout</param>
    /// <param name="pageId">The page the component is on</param>
    /// <param name="layoutId">The layout folder of the page</param>
    /// <param name="maxCount">The maximum number of rows</param>
    /// <param name="childLayout">The layout of the children from <see cref="ParseChildLayout"/></param>
    /// <param name="children">The components named in <see cref="ChildLayout.ChildIds"/>, in that order</param>
    internal static RepeatingGroupComponent Parse(
        JsonElement componentElement,
        string pageId,
        string layoutId,
        int maxCount,
        ChildLayout childLayout,
        ImmutableArray<BaseLayoutComponent> children
    )
    {
        var id = ParseId(componentElement);
        var type = ParseType(componentElement);
        var dataModelBindings = ParseDataModelBindings(componentElement);

        if (!dataModelBindings.TryGetValue("group", out var groupModelBinding))
        {
            throw new JsonException($"{type} must have a 'group' data model binding.");
        }

        if (string.IsNullOrWhiteSpace(groupModelBinding.Field))
        {
            throw new JsonException(
                "must have 'dataModelBindings.group' which is a non-empty string or object with a non-empty 'field'."
            );
        }

        var beforeCount = childLayout.BeforeIds.Length;
        var repeatingCount = childLayout.RepeatingIds.Length;
        var removeWhenHidden = ParseRemoveWhenHiddenExpression(componentElement);
        var textResourceBindings = ParseTextResourceBindings(componentElement);
        var hiddenRow = ParseExpression(componentElement, "hiddenRow", ExpressionValue.False);

        return new RepeatingGroupComponent
        {
            Id = id,
            Type = type,
            PageId = pageId,
            LayoutId = layoutId,
            Required = ParseRequiredExpression(componentElement),
            ReadOnly = ParseReadOnlyExpression(componentElement),
            Hidden = ParseHiddenExpression(componentElement),
            RemoveWhenHidden = removeWhenHidden,
            DataModelBindings = dataModelBindings,
            TextResourceBindings = textResourceBindings,
            // RepeatingGroupComponent properties
            MaxCount = maxCount,
            GroupModelBinding = groupModelBinding,
            HiddenRow = hiddenRow,
            RowComponent = new RepeatingGroupRowComponent()
            {
                Id = $"{id}__group_row",
                PageId = pageId,
                LayoutId = layoutId,
                DataModelBindings = dataModelBindings,
                RemoveWhenHidden = removeWhenHidden,
                Type = "repeatingGroupRow",
                // We don't have a row level readOnly, only at the group or child component level
                ReadOnly = Expression.False,
                // We don't have a row level required, only at the group or child component level
                Required = Expression.False,
                TextResourceBindings = textResourceBindings,
                Hidden = hiddenRow,
                GroupModelBinding = groupModelBinding,
            },
            RowsBefore = childLayout.RowsBefore,
            RowsAfter = childLayout.RowsAfter,
            BeforeChildren = children[..beforeCount],
            RepeatingChildren = children.Slice(beforeCount, repeatingCount),
            AfterChildren = children[(beforeCount + repeatingCount)..],
            Children = children,
        };
    }

    private static ImmutableArray<GridComponent.GridRowConfig> ParseGridConfig(
        string propertyName,
        JsonElement componentElement
    )
    {
        if (
            componentElement.TryGetProperty(propertyName, out JsonElement gridConfigElement)
            && gridConfigElement.ValueKind != JsonValueKind.Null
        )
        {
            return GridComponent.DeserializeRows(gridConfigElement, propertyName);
        }

        return [];
    }

    /// <summary>
    /// Maximum number of repetitions of this repeating group
    /// </summary>
    public required int MaxCount { get; init; }

    /// <summary>
    /// List of rows before the repeating group, used to associate components that are not repeated to the repeating group for layout purposes
    /// </summary>
    public required ImmutableArray<GridComponent.GridRowConfig> RowsBefore
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// List of rows after the repeating group, used to associate components that are not repeated to the repeating group for layout purposes
    /// </summary>
    public required ImmutableArray<GridComponent.GridRowConfig> RowsAfter
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// Model binding for the group that defines the number of repetitions of the repeating group.
    /// </summary>
    public required ModelBinding GroupModelBinding { get; init; }

    /// <summary>
    /// The expression that determines if the row is hidden.
    /// </summary>
    public required Expression HiddenRow { get; init; }

    /// <summary>
    /// Child components that are repeated for each row in the repeating group.
    /// </summary>
    public required ImmutableArray<BaseLayoutComponent> RepeatingChildren
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// Child components that are not repeated and come before the repeating group
    /// </summary>
    public required ImmutableArray<BaseLayoutComponent> BeforeChildren
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// Child components that are not repeated and come after the repeating group
    /// </summary>
    public required ImmutableArray<BaseLayoutComponent> AfterChildren
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// The component used for the context of each row
    /// </summary>
    public required RepeatingGroupRowComponent RowComponent { get; init; }

    internal static int[] GetSubRowIndexes(int[]? baseIndexes, int index)
    {
        if (baseIndexes is null || baseIndexes.Length == 0)
        {
            return new[] { index };
        }
        var result = new int[baseIndexes.Length + 1];
        Array.Copy(baseIndexes, result, baseIndexes.Length);
        result[^1] = index;
        return result;
    }

    /// <inheritdoc />
    public override async Task<ComponentContext> GetContext(
        IInstanceDataAccessor dataAccessor,
        DataElementIdentifier defaultDataElementIdentifier,
        int[]? rowIndexes,
        IReadOnlyDictionary<string, UiFolderComponent> layoutsLookup
    )
    {
        var childContexts = new List<ComponentContext>();

        foreach (var child in BeforeChildren)
        {
            childContexts.Add(
                await child.GetContext(dataAccessor, defaultDataElementIdentifier, rowIndexes, layoutsLookup)
            );
        }

        var formDataWrapper = await dataAccessor.GetFormDataWrapper(GroupModelBinding, defaultDataElementIdentifier);
        int rowCount = formDataWrapper?.GetRowCount(GroupModelBinding.Field, rowIndexes ?? []) ?? 0;

        for (int i = 0; i < rowCount; i++)
        {
            var subRowIndexes = GetSubRowIndexes(rowIndexes, i);
            List<ComponentContext> rowChildren = new(RepeatingChildren.Length);
            foreach (var child in RepeatingChildren)
            {
                rowChildren.Add(
                    await child.GetContext(dataAccessor, defaultDataElementIdentifier, subRowIndexes, layoutsLookup)
                );
            }

            childContexts.Add(
                new ComponentContext(
                    dataAccessor,
                    RowComponent,
                    subRowIndexes,
                    defaultDataElementIdentifier,
                    rowChildren
                )
            );
        }

        foreach (var child in AfterChildren)
        {
            childContexts.Add(
                await child.GetContext(dataAccessor, defaultDataElementIdentifier, rowIndexes, layoutsLookup)
            );
        }

        return new ComponentContext(dataAccessor, this, rowIndexes, defaultDataElementIdentifier, childContexts);
    }
}

/// <summary>
/// Component for each row (not read from JSON layout, but created when parsing the repeating group).
/// </summary>
public sealed class RepeatingGroupRowComponent : BaseComponent
{
    /// <summary>
    /// Model binding for the group
    /// </summary>
    public required ModelBinding GroupModelBinding { get; init; }

    /// <inheritdoc />
    public override async Task<bool> IsHidden(ComponentContext context)
    {
        var rowValue = await context.State.GetModelData(
            GroupModelBinding,
            context.DataElementIdentifier,
            context.RowIndices
        );
        // The row is always considered hidden if the row is null in the data model
        if (rowValue is null)
        {
            return true;
        }

        return await base.IsHidden(context);
    }
}
