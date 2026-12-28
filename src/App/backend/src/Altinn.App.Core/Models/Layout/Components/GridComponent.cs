using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Models.Layout.Components;

/// <summary>
/// Tag component to signify that this is a grid component
/// </summary>
public sealed class GridComponent : ReferenceComponent
{
    /// <summary>
    /// Parser for GridComponent
    /// </summary>
    /// <param name="componentElement">The component in the layout</param>
    /// <param name="pageId">The page the component is on</param>
    /// <param name="layoutId">The layout folder of the page</param>
    /// <param name="rows">The rows from <see cref="ParseRows"/></param>
    /// <param name="children">The components in the cells of <paramref name="rows"/>, in order</param>
    internal static GridComponent Parse(
        JsonElement componentElement,
        string pageId,
        string layoutId,
        ImmutableArray<GridRowConfig> rows,
        ImmutableArray<BaseLayoutComponent> children
    )
    {
        return new GridComponent
        {
            // BaseComponent properties
            Id = ParseId(componentElement),
            Type = ParseType(componentElement),
            PageId = pageId,
            LayoutId = layoutId,
            Required = ParseRequiredExpression(componentElement),
            ReadOnly = ParseReadOnlyExpression(componentElement),
            Hidden = ParseHiddenExpression(componentElement),
            RemoveWhenHidden = ParseRemoveWhenHiddenExpression(componentElement),
            DataModelBindings = ParseDataModelBindings(componentElement),
            TextResourceBindings = ParseTextResourceBindings(componentElement),
            // GridComponent properties
            Rows = rows,
            Children = children,
        };
    }

    /// <summary>
    /// Parse the "rows" property, whose cells name the children of the grid.
    /// </summary>
    internal static ImmutableArray<GridRowConfig> ParseRows(JsonElement componentElement)
    {
        if (!componentElement.TryGetProperty("rows", out JsonElement rowsElement))
        {
            throw new JsonException("GridComponent must have a \"rows\" property.");
        }

        return DeserializeRows(rowsElement, "rows");
    }

    /// <summary>
    /// Deserialize a JSON array of grid rows (used for "rows" in Grid and "rowsBefore"/"rowsAfter" in RepeatingGroup).
    /// </summary>
    /// <remarks>
    /// A row must have <c>"cells"</c>, but <c>"cells": null</c> is a row without cells.
    /// </remarks>
    internal static ImmutableArray<GridRowConfig> DeserializeRows(JsonElement rowsElement, string propertyName)
    {
        if (rowsElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException($"\"{propertyName}\" must be an array.");
        }

        foreach (var rowElement in rowsElement.EnumerateArray())
        {
            if (rowElement.ValueKind == JsonValueKind.Object && !rowElement.TryGetProperty("cells", out _))
            {
                throw new JsonException($"Each row in \"{propertyName}\" must have a \"cells\" array.");
            }
        }

        return rowsElement.Deserialize<ImmutableArray<GridRowConfig>>();
    }

    /// <summary>
    /// The component ids referenced by the cells of the rows, in order.
    /// </summary>
    internal static ImmutableArray<string> GetComponentIds(ImmutableArray<GridRowConfig> rows) =>
        [.. rows.SelectMany(r => r.Cells).Select(c => c?.ComponentId).OfType<string>()];

    /// <summary>
    /// Content from the "rows" property in the JSON representation of the grid component.
    /// </summary>
    public required ImmutableArray<GridRowConfig> Rows { get; init; }

    /// <summary>
    /// Class for parsing a Grid component's rows and cells and extracting the child component IDs
    /// </summary>
    public sealed class GridRowConfig
    {
        /// <summary>
        /// Create a grid row
        /// </summary>
        public GridRowConfig(ImmutableArray<GridCellConfig?> cells)
        {
            Cells = cells.IsDefault ? [] : cells;
        }

        [JsonConstructor]
        private GridRowConfig(ImmutableArray<GridCellConfig?>? jsonCells)
        {
            Cells = jsonCells ?? [];
        }

        /// <summary>
        /// List of cells in the grid row, each cell can optionally refer to a component ID (or static headers we don't care about in backend)
        /// </summary>
        [JsonIgnore]
        public ImmutableArray<GridCellConfig?> Cells { get; }

        // "cells" in JSON. Nullable, so that the JSON constructor can read null, which an ImmutableArray can't be.
        [JsonInclude]
        [JsonPropertyName("cells")]
        internal ImmutableArray<GridCellConfig?>? JsonCells => Cells;
    }

    /// <summary>
    /// Config for a cell in a grid row that refers to a component ID
    /// </summary>
    /// <remarks>
    /// The JSON schema allows different types of cells (polymorphism), but they are only important visually
    /// and can be ignored for backend processing.
    /// </remarks>
    public sealed class GridCellConfig
    {
        /// <summary>
        /// The component ID of the cell
        /// </summary>
        [JsonPropertyName("component")]
        public string? ComponentId { get; init; }
    }
}
