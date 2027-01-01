//! The app's tables.

use std::num::NonZeroU32;

use typst::{
    foundations::{Content, NativeElement, Packed, Smart::Custom},
    layout::{Alignment, Celled, Sides, Sizing, TrackSizings, VAlignment},
    model::{TableCell, TableChild, TableElem, TableHeader, TableItem},
    pdf::{TableCellKind, TableHeaderScope},
};

use crate::{
    blocks::{HeadingLook, blocks, count, horizontal, title_with_description},
    context::{self, Context, RowKind},
    document::{Answer, BlockKind, Cell, Field, Row, Table},
    elements::{Styled, block, inset, join, share, spacing, whole},
    look::{self, *},
    rich_text::{Flow, rich_text},
};

pub fn table(table: &Table, at: Context) -> Content {
    let look = look::table(table.kind);
    let title_look = HeadingLook {
        size: Some(look.title_size),
        weight: look.title_weight,
        below: GAP_WITHIN,
        ..HeadingLook::default()
    };
    let title = title_with_description(
        table.title.as_deref(),
        table.description.as_deref(),
        STANDARD_LEVEL,
        title_look,
        at,
    )
    .colored(look.title_color);
    let columns = table.rows.iter().map(count_columns).max().unwrap_or_default().max(1);
    let widths = column_widths(&table.widths, columns);

    // Apps also mark rows of totals as headings. Those are not repeated on the next page, and are no headings of the rows
    // below.
    let is_heading = |row: &&Row| row.is_header && !has_answers(row);
    let leading = table.rows.iter().take_while(is_heading).count();
    let (headings, rows) = table.rows.split_at(leading);
    let mut children = Vec::new();
    if !headings.is_empty() {
        let cells = headings.iter().flat_map(|row| cells(row, &widths, &look, at)).collect();
        children.push(TableChild::Header(Packed::new(TableHeader::new(cells))));
    }
    for row in rows {
        let mut cells = cells(row, &widths, &look, at);
        if is_heading(&row) {
            let level = NonZeroU32::MIN.saturating_add(1);
            let heading = TableHeader::new(cells).with_level(level).with_repeat(false);
            children.push(TableChild::Header(Packed::new(heading)));
        } else {
            if row.is_header
                && let Some(TableItem::Cell(first)) = cells.first_mut()
            {
                let heading = TableCellKind::Header(NonZeroU32::MIN, TableHeaderScope::Row);
                first.kind.set(Custom(heading));
            }
            children.extend(cells.into_iter().map(TableChild::Item));
        }
    }
    let table = TableElem::new(children)
        .with_columns(TrackSizings(
            widths.into_iter().map(share).collect::<Vec<Sizing>>().into(),
        ))
        .with_stroke(Celled::Value(Sides::splat(Some(None))));

    Content::sequence([title, whole(table).with_above(spacing(0.0)).pack()]).colored(look.text_color)
}

fn cells(row: &Row, widths: &[f64], look: &TableLook, at: Context) -> Vec<TableItem> {
    let part = if row.is_header { look.header } else { look.row };
    // What is in a heading is a part of it, also when it is another table
    let kind = if row.is_header || at.is_in_header_row() {
        RowKind::Header
    } else if row.is_total {
        RowKind::Total
    } else {
        RowKind::Ordinary
    };
    let line = part.line.map(Line::shared_stroke);
    let fill = if row.is_read_only { Some(GRAY_FILL) } else { part.fill };
    let vertical = if part.is_centered {
        VAlignment::Horizon
    } else {
        VAlignment::Top
    };
    let framed = |body: Content| {
        TableCell::new(body)
            .with_stroke(Sides {
                bottom: Some(line.clone()),
                ..Sides::default()
            })
            .with_fill(Custom(fill.map(Color::paint)))
            .with_inset(Custom(inset(look.inset_x, part.inset_y)))
    };

    let part_of_line = at.line_width / widths.iter().sum::<f64>();
    let mut rest = widths;
    let mut cells: Vec<_> = row
        .cells
        .iter()
        .map(|cell| {
            let (columns, after) = rest.split_at(column_span(cell));
            rest = after;
            let width = columns.iter().sum::<f64>() * part_of_line - 2.0 * look.inset_x;
            let at = Context {
                cell: Some(context::Cell {
                    row: kind,
                    is_single_text: is_single_text(cell),
                }),
                is_in_group: true,
                ..at.with_width(width).with_size(part.size)
            };
            let body = cell_content(cell, at).sized(part.size).weighted(part.weight);

            framed(body)
                .with_colspan(count(columns.len()))
                .with_align(Custom(Alignment::Both(horizontal(cell.align), vertical)))
        })
        .collect();
    cells.extend(rest.iter().map(|_| framed(Content::empty())));

    cells
        .into_iter()
        .map(|cell| TableItem::Cell(Packed::new(cell)))
        .collect()
}

fn cell_content(cell: &Cell, at: Context) -> Content {
    let description = cell.description.as_ref().map(|description| {
        let text = rich_text(description, Flow::Block, at.with_size(SMALL_SIZE));

        block(text.sized(SMALL_SIZE).weighted(REGULAR))
            .with_above(spacing(GAP_TIGHT))
            .pack()
    });

    join([Some(blocks(&cell.blocks, at)), description])
}

fn is_single_text(cell: &Cell) -> bool {
    let is_text = |kind: &BlockKind| match kind {
        BlockKind::Text { .. } => true,
        BlockKind::Field(field) => is_text_answer(field),
        _ => false,
    };

    cell.description.is_none() && matches!(&cell.blocks[..], [only] if is_text(&only.kind))
}

fn has_answers(row: &Row) -> bool {
    let is_answer = |kind: &BlockKind| matches!(kind, BlockKind::Field(field) if is_text_answer(field));

    row.cells
        .iter()
        .flat_map(|cell| &cell.blocks)
        .any(|block| is_answer(&block.kind))
}

fn is_text_answer(field: &Field) -> bool {
    matches!(
        field.answer,
        Answer::Value { .. } | Answer::Label { .. } | Answer::None { .. }
    )
}

fn column_span(cell: &Cell) -> usize {
    cell.column_span.unwrap_or(1)
}

fn count_columns(row: &Row) -> usize {
    row.cells.iter().map(column_span).sum()
}

/// The columns that the app gives no width share what is left, and always have some.
fn column_widths(widths: &[Option<f64>], columns: usize) -> Vec<f64> {
    let set: Vec<f64> = widths.iter().copied().flatten().collect();
    let shared = columns.saturating_sub(set.len()).max(1);
    let rest = ((1.0 - set.iter().sum::<f64>()) / shared as f64).max(0.05);

    (0..columns)
        .map(|index| widths.get(index).copied().flatten().unwrap_or(rest))
        .collect()
}
