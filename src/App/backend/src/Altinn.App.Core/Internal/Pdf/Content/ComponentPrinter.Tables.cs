using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

// Grids
internal sealed partial class ComponentPrinter
{
    private async Task<Printed> PrintGrid(PrintRequest request)
    {
        FixedRows rows = await FixedRows.Read(
            request.GetSettings<GridSettings>().Rows,
            request.Context,
            sources.Expressions
        );
        if (request.Options.IsLegacy)
        {
            // The older Summary has the answers in a grid below each other, with the titles of their own components
            IEnumerable<ComponentContext> fields = rows
                .Cells.Where(cell => cell.Columns.Any(column => !rows.HiddenColumns.Contains(column)))
                .Select(cell => FindChild(request.Context, cell.Settings?.Component))
                .OfType<ComponentContext>()
                .Where(field => new PlacedComponent(field, request.Scope).Type.HasAnswer);
            return Printed.Container(
                await Print(fields, request.Scope, request.Options),
                blocks => new Group(blocks) { Kind = GroupKind.GridAnswers }
            );
        }

        List<double?> widths = rows.GetWidths();
        if (widths.Count == 0)
        {
            return Printed.Hidden;
        }

        List<Printed> answers = [];
        List<TableRow> table = await PrintFixedRows(request, rows, rows.HiddenColumns, alignments: [], answers);
        Table block = await ShowTable(request, TableKind.Grid, table, Widths.WidenOuterColumns(widths));
        return Printed.Container(answers, _ => block);
    }

    /// <param name="request">The component that has the rows.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="hiddenColumns">The columns that the table does not have.</param>
    /// <param name="alignments">Those of the columns that it has, for cells that the rows do not align themselves.</param>
    /// <param name="answers">Gets the answers in the rows.</param>
    private async Task<List<TableRow>> PrintFixedRows(
        PrintRequest request,
        FixedRows rows,
        IReadOnlySet<int> hiddenColumns,
        IReadOnlyList<Alignment> alignments,
        List<Printed> answers
    )
    {
        List<TableRow> table = [];
        Dictionary<int, string?> columnAlignments = [];
        foreach (FixedRow row in rows.Rows)
        {
            if (await IsRowHidden(row, request))
            {
                continue;
            }

            List<Printed> rowAnswers = [];
            List<TableCell> cells = [];
            int nextColumn = 0;
            foreach (FixedCell cell in row.Cells)
            {
                GridCellSettings? settings = cell.Settings;
                if (row.Settings.Header && settings?.ColumnOptions is { } options)
                {
                    columnAlignments[cell.Column] = options.AlignText;
                }

                List<int> shown = [.. cell.Columns.Where(column => !hiddenColumns.Contains(column))];
                if (shown.Count == 0)
                {
                    continue;
                }

                // Rows around those of a repeating group cannot take a column from them, only leave it blank
                bool isBlank = shown.TrueForAll(rows.HiddenColumns.Contains);
                TableCell printed = await PrintFixedCell(isBlank ? null : settings, request, rowAnswers);
                // The app ignores an alignment that the layout gives the title of a component
                string? alignment = settings?.LabelFrom is null
                    ? settings?.AlignText ?? columnAlignments.GetValueOrDefault(cell.Column)
                    : null;
                nextColumn += shown.Count;
                cells.Add(
                    printed with
                    {
                        ColumnSpan = shown.Count > 1 ? shown.Count : null,
                        // A sum that begins in an earlier column still ends below the numbers it is the sum of
                        Align = alignment is null
                            ? alignments.ElementAtOrDefault(nextColumn - 1)
                            : Widths.GetAlignment(alignment),
                    }
                );
            }

            answers.AddRange(rowAnswers);
            bool isEmpty =
                rowAnswers.Count > 0 && rowAnswers.TrueForAll(answer => answer.Content is PrintedContent.Empty);
            if (cells.Count > 0 && !(isEmpty && request.Overrides.HideEmptyRows is true))
            {
                table.Add(new TableRow(cells) { IsHeader = row.Settings.Header, IsReadOnly = row.Settings.ReadOnly });
            }
        }

        return table;
    }

    /// <summary>Whether the row has components and the user has seen none of them.</summary>
    private async Task<bool> IsRowHidden(FixedRow row, PrintRequest request)
    {
        List<string> ids = [.. row.Cells.Select(cell => cell.Settings?.Component).OfType<string>()];
        foreach (string id in ids)
        {
            if (
                FindChild(request.Context, id) is { } component
                && !await IsHidden(new PrintRequest(component, request.Scope, request.Options))
            )
            {
                return false;
            }
        }

        return ids.Count > 0;
    }

    private async Task<TableCell> PrintFixedCell(GridCellSettings? cell, PrintRequest request, List<Printed> answers) =>
        cell switch
        {
            { Text: { } text } => Cells.Text(await sources.Texts.Translate(text, request.Context)),
            { LabelFrom: { } id } => await PrintTitleCell(
                request.Scope.FindComponent(id, request.Context),
                hasDescription: true,
                "title"
            ),
            { Component: { } id } => await PrintAnswerCell(FindChild(request.Context, id), request, answers),
            _ => Cells.Text(null),
        };

    /// <summary>The first title that the component has.</summary>
    private async Task<TableCell> PrintTitleCell(
        ComponentContext? component,
        bool hasDescription,
        params string[] titles
    ) =>
        component is null
            ? Cells.Text(null)
            : Cells.Text(await sources.Texts.GetBinding(component, titles)) with
            {
                Description = hasDescription ? await sources.Texts.GetBinding(component, "description") : null,
            };

    /// <summary>The component without its label, which the table's own texts replace, and blank without an answer.</summary>
    private async Task<TableCell> PrintAnswerCell(
        ComponentContext? component,
        PrintRequest table,
        List<Printed> answers
    )
    {
        if (component is null)
        {
            return Cells.Text(null);
        }

        Printed printed = await Print(new PrintRequest(component, table.Scope, table.Options) { IsInCell = true });
        answers.Add(printed);
        return new TableCell(printed.Block is { } block ? [block] : []);
    }
}
