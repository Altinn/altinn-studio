using System.Text.Json;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Rows that the layout spells out, cell by cell, with the columns that each cell covers.</summary>
internal sealed class FixedRows
{
    private FixedRows(IReadOnlyList<FixedRow> rows, HashSet<int> hiddenColumns)
    {
        Rows = rows;
        HiddenColumns = hiddenColumns;
    }

    public IReadOnlyList<FixedRow> Rows { get; }

    /// <summary>The columns that the first heading row hides, which decides for all the rows in the form too.</summary>
    public IReadOnlySet<int> HiddenColumns { get; }

    public IEnumerable<FixedCell> Cells => Rows.SelectMany(row => row.Cells);

    /// <param name="settings">The rows in the layout.</param>
    /// <param name="context">The component that has them.</param>
    /// <param name="expressions">What evaluates the expressions in them.</param>
    public static async Task<FixedRows> Read(
        IReadOnlyList<GridRowSettings> settings,
        ComponentContext context,
        PrintExpressions expressions
    )
    {
        List<FixedRow> rows = [];
        foreach (GridRowSettings row in settings)
        {
            List<FixedCell> cells = [];
            int column = 0;
            foreach (GridCellSettings? cell in row.Cells)
            {
                int span =
                    cell?.CellStyle?.ColSpan is { } expression
                    && await expressions.Evaluate(expression, context)
                        is { ValueKind: JsonValueKind.Number, Number: > 1 } columns
                        ? (int)columns.Number
                        : 1;
                cells.Add(new FixedCell(cell, column, span));
                column += span;
            }

            rows.Add(new FixedRow(row, cells));
        }

        HashSet<int> hidden = [];
        foreach (FixedCell cell in rows.Find(row => row.Settings.Header)?.Cells ?? [])
        {
            if (await expressions.IsTrue(cell.Settings?.ColumnOptions?.Hidden, context))
            {
                hidden.UnionWith(cell.Columns);
            }
        }

        return new FixedRows(rows, hidden);
    }

    /// <summary>
    /// The widest that a header or a cell asks each column to be, as browsers size the columns of tables, without the
    /// hidden columns.
    /// </summary>
    public List<double?> GetWidths()
    {
        double?[] widths = new double?[Cells.Select(cell => cell.Column + cell.Span).DefaultIfEmpty().Max()];
        foreach (FixedRow row in Rows)
        {
            foreach (FixedCell cell in row.Cells.Where(cell => cell.Span == 1))
            {
                double? ofColumn = row.Settings.Header
                    ? Widths.GetColumnShare(cell.Settings?.ColumnOptions?.Width)
                    : null;
                double?[] asked = [widths[cell.Column], ofColumn, Widths.GetColumnShare(cell.Settings?.Width)];
                widths[cell.Column] = asked.Max();
            }
        }

        return [.. widths.Where((_, column) => !HiddenColumns.Contains(column))];
    }
}

internal sealed record FixedRow(GridRowSettings Settings, IReadOnlyList<FixedCell> Cells);

/// <param name="Settings">What the layout says about the cell, or null when it is blank.</param>
/// <param name="Column">The first column that it covers.</param>
/// <param name="Span">How many columns it covers.</param>
internal sealed record FixedCell(GridCellSettings? Settings, int Column, int Span)
{
    public IEnumerable<int> Columns => Enumerable.Range(Column, Span);
}
