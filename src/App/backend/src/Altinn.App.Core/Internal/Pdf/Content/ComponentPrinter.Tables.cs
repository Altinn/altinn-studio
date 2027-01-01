using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Internal.Pdf.Content;

// Repeating groups and grids
internal sealed partial class ComponentPrinter
{
    private async Task<Printed> PrintRepeatingGroup(PrintRequest request)
    {
        List<ComponentContext> rows = [];
        foreach (ComponentContext child in request.Context.ChildContexts)
        {
            if (child.Component is RepeatingGroupRowComponent && !await sources.Expressions.IsHidden(child))
            {
                rows.Add(child);
            }
        }

        if (rows.Count == 0)
        {
            return await PrintWithoutRows(request);
        }

        // The form shows a repeating group as a table unless every row is open, and a summary shows the rows below each
        // other
        RepeatingGroupSettings settings = request.GetSettings<RepeatingGroupSettings>();
        bool isTable = request.Options.IsSummary
            ? request.Overrides.Display == "table"
            : settings.Edit?.Mode != "showAll";
        return isTable ? await PrintAsTable(request, settings, rows)
            : request.Options.IsLegacy ? await PrintInLegacySummary(request, settings, rows)
            : await PrintAsRows(request, settings, rows);
    }

    private async Task<Printed> PrintWithoutRows(PrintRequest request)
    {
        Field? field = request.IsInCell ? null : await ShowField(request, answer: null);
        // The older Summary has no line below it
        Block? block =
            field is not null && request.Options.Kind is GroupKind.OldSummary
                ? new Group([field]) { Kind = GroupKind.OldSummaryWithoutLines }
                : field;
        return new Printed(block, await GetContent(request, isEmpty: true));
    }

    private async Task<Printed> PrintAsRows(
        PrintRequest request,
        RepeatingGroupSettings settings,
        List<ComponentContext> rows
    )
    {
        List<List<Printed>> printed = await PrintRows(request, settings, rows, request.Options);
        var block = new Rows(printed.ConvertAll(Printed.Blocks))
        {
            Title = await GetTitle(request),
            Description = await GetDescription(request),
            IsNested = request.Options.IsSummary && request.Context.Parent?.Component is not PageComponent,
        };
        return Printed.Container([.. printed.SelectMany(row => row)], _ => block);
    }

    /// <summary>
    /// The older Summary has one title and boxes, or repeats the title for each row of a large group. Without a title or a
    /// page break, a line has to say where the next row begins.
    /// </summary>
    private async Task<Printed> PrintInLegacySummary(
        PrintRequest request,
        RepeatingGroupSettings settings,
        List<ComponentContext> rows
    )
    {
        bool isLarge = request.Options.IsLargeGroup;
        SummaryOptions options = isLarge ? request.Options.InRow() : request.Options.InBox();
        List<List<Printed>> printed = await PrintRows(request, settings, rows, options);
        List<List<Block>> blocks = printed.ConvertAll(Printed.Blocks);
        string? title = await GetTitle(request);
        bool isOnOwnPage = await IsAlways(
            request.GetSettings<CommonSettings>().PageBreak?.BreakBefore,
            request.Context
        );
        Block block =
            !isLarge ? new Group(blocks.ConvertAll(row => new Group(row) { Kind = GroupKind.Box })) { Title = title }
            : title is null && !isOnOwnPage ? new Rows(blocks)
            : new Group(
                blocks.ConvertAll(row => new Group(row)
                {
                    Title = title,
                    TitleLevel = 2,
                    BreakBefore = isOnOwnPage,
                })
            );
        return Printed.Container([.. printed.SelectMany(row => row)], _ => block);
    }

    /// <summary>What is in each row, without what the user never sees in an open one.</summary>
    private async Task<List<List<Printed>>> PrintRows(
        PrintRequest request,
        RepeatingGroupSettings settings,
        List<ComponentContext> rows,
        SummaryOptions options
    )
    {
        HashSet<string> hidden = [];
        foreach (string id in rows[0].ChildContexts.Select(child => child.Component?.Id).OfType<string>())
        {
            if (settings.HidesInRows(id) || (options.IsSummary && await IsColumnHidden(id, settings, request.Context)))
            {
                hidden.Add(id);
            }
        }

        List<List<Printed>> printed = [];
        foreach (ComponentContext row in rows)
        {
            IEnumerable<ComponentContext> shown = row.ChildContexts.Where(child =>
                !hidden.Contains(child.Component?.Id ?? "")
            );
            printed.Add(await Print(shown, request.Scope, options));
        }

        return printed;
    }

    private async Task<Printed> PrintAsTable(
        PrintRequest request,
        RepeatingGroupSettings settings,
        List<ComponentContext> rows
    )
    {
        PrintExpressions expressions = sources.Expressions;
        FixedRows before = await FixedRows.Read(settings.RowsBefore, request.Context, expressions);
        FixedRows after = await FixedRows.Read(settings.RowsAfter, request.Context, expressions);
        (List<BaseComponent> columns, HashSet<int> hiddenColumns) = await GetColumns(
            request,
            settings,
            rows[0],
            [.. before.Cells, .. after.Cells]
        );
        List<Alignment> alignments = columns.ConvertAll(column => GetAlignment(column, settings, request.Scope));
        List<TableCell> titles = [];
        foreach ((int index, BaseComponent column) in columns.Index())
        {
            TableCell title = await PrintTitleCell(
                FindChild(rows[0], column.Id),
                hasDescription: request.Options.IsSummary,
                "tableTitle",
                "title"
            );
            titles.Add(title with { Align = alignments[index] });
        }

        List<Printed> answers = [];
        List<TableRow> table = [.. await PrintExtraRows(before), new TableRow(titles) { IsHeader = true }];
        foreach (ComponentContext row in rows)
        {
            List<TableCell> cells = [];
            foreach ((int index, BaseComponent column) in columns.Index())
            {
                TableCell cell = await PrintAnswerCell(
                    FindChild(row, column.Id),
                    request,
                    answers,
                    isHiddenOnlyInRows: IsHiddenOnlyInRows(column, settings)
                );
                cells.Add(cell with { Align = alignments[index] });
            }

            table.Add(new TableRow(cells));
        }

        table.AddRange(await PrintExtraRows(after));
        IEnumerable<double?> widths = columns.Select(column =>
            Widths.GetColumnShare(settings.TableColumns?.GetValueOrDefault(column.Id)?.Width)
        );
        Table block = await ShowTable(request, TableKind.RepeatingGroup, table, Widths.WidenOuterColumns([.. widths]));
        return Printed.Container(answers, _ => block);

        async Task<IEnumerable<TableRow>> PrintExtraRows(FixedRows extraRows) =>
            (await PrintFixedRows(request, extraRows, hiddenColumns, alignments, answers)).Select(row =>
                row with
                {
                    IsTotal = true,
                    IsReadOnly = row.IsReadOnly && !request.Options.IsSummary,
                }
            );
    }

    /// <summary>
    /// Whether the column is one that the app keeps out of the open rows by hiding its component always. The form's table
    /// shows it anyway, unless the user is to fill it in there.
    /// </summary>
    private static bool IsHiddenOnlyInRows(BaseComponent column, RepeatingGroupSettings settings) =>
        column.Hidden.IsLiteralValue
        && column.Hidden.ValueUnion.ToBoolLoose() is true
        && !settings.IsEditedInTable(column.Id);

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

    /// <summary>
    /// The components that have a column each, in order, and which columns the table has without those that are hidden.
    /// </summary>
    private async Task<(List<BaseComponent> Shown, HashSet<int> Hidden)> GetColumns(
        PrintRequest request,
        RepeatingGroupSettings settings,
        ComponentContext firstRow,
        List<FixedCell> extraCells
    )
    {
        IEnumerable<PlacedComponent> candidates = settings.TableHeaders is { } chosen
            ? chosen
                .Distinct()
                .Select(id => FindChild(firstRow, id))
                .OfType<ComponentContext>()
                .Select(child => new PlacedComponent(child, request.Scope))
            : firstRow
                .ChildContexts.Select(child => new PlacedComponent(child, request.Scope))
                .Where(child => child.Type.HasAnswer);

        List<BaseComponent> shown = [];
        HashSet<int> hidden = [];
        foreach ((int index, PlacedComponent column) in candidates.Index())
        {
            // A summary has no column for a button, unless there is something else in it
            bool hasNoContent =
                request.Options.IsSummary
                && !HasContent(column)
                && !extraCells.Exists(cell =>
                    cell.Columns.Contains(index)
                    && (
                        cell.Settings is { Text.Length: > 0 }
                        || (
                            FindChild(request.Context, cell.Settings?.Component) is { } answer
                            && HasContent(new PlacedComponent(answer, request.Scope))
                        )
                    )
                );
            if (
                hasNoContent
                || request.Scope.IsExcluded(column.Component)
                || await IsColumnHidden(column.Component.Id, settings, request.Context)
            )
            {
                hidden.Add(index);
            }
            else
            {
                shown.Add(column.Component);
            }
        }

        return (shown, hidden);

        static bool HasContent(PlacedComponent component) =>
            component.Type.Kind is not (ComponentKind.Control or ComponentKind.LayoutOnly);
    }

    private async Task<bool> IsColumnHidden(
        string componentId,
        RepeatingGroupSettings settings,
        ComponentContext group
    ) => await sources.Expressions.IsTrue(settings.TableColumns?.GetValueOrDefault(componentId)?.Hidden, group);

    /// <summary>A column with settings of its own has numbers to the right unless the app says otherwise.</summary>
    private static Alignment GetAlignment(BaseComponent component, RepeatingGroupSettings settings, PrintScope scope)
    {
        if (settings.TableColumns?.GetValueOrDefault(component.Id) is not { } column)
        {
            return Alignment.Start;
        }

        NumberFormatting? formatting =
            ComponentTypes.Get(component.Type).Name == "Input"
                ? scope.GetSettings<NumberSettings>(component).Formatting
                : null;
        return Widths.GetAlignment(
            column.AlignText ?? formatting?.Align ?? (formatting?.Number is null ? null : "right")
        );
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
        List<Printed> answers,
        bool isHiddenOnlyInRows = false
    )
    {
        if (component is null)
        {
            return Cells.Text(null);
        }

        Printed printed = await Print(
            new PrintRequest(component, table.Scope, table.Options)
            {
                IsInCell = true,
                IsHiddenOnlyInRows = isHiddenOnlyInRows,
            }
        );
        answers.Add(printed);
        return new TableCell(printed.Block is { } block ? [block] : []);
    }
}
