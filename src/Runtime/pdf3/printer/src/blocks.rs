//! What a document consists of besides answers. Typst decides where on the pages it goes.

use std::num::NonZeroUsize;

use typst::{
    foundations::{Content, NativeElement, Packed, Recipe, Selector, Smart::Custom, Styles, Transformation},
    layout::{BlockElem, ColbreakElem, GridCell, GridChild, GridElem, GridItem, Length, TrackSizings},
    model::{HeadingElem, ParElem},
    syntax::Span,
    text::{FontWeight, TextElem},
};

use crate::{
    answers::field,
    context::Context,
    document::{Block, BlockKind},
    elements::*,
    look::*,
};

const COLUMNS: usize = 12;
const COLUMN_GAP: f64 = 12.0;

pub fn blocks(blocks: &[Block], at: Context) -> Content {
    let mut content = Vec::new();
    for line in into_lines(blocks) {
        if line.iter().any(|block| block.break_before) {
            content.push(page_break());
        }
        content.push(match line {
            [only] if width(only) == COLUMNS => block_content(only, at),
            _ => blocks_in_columns(line, at),
        });
        if line.iter().any(|block| block.break_after) {
            content.push(page_break());
        }
    }

    Content::sequence(content)
}

/// Blocks beside each other. The columns are in the same places in every line.
fn blocks_in_columns(line: &[Block], at: Context) -> Content {
    let column = (at.line_width + COLUMN_GAP) / COLUMNS as f64;
    let cells = line.iter().map(|block| {
        let span = width(block);
        let at = at.with_width(column * span as f64 - COLUMN_GAP);
        let body = block_content(block, at);
        let cell = GridCell::new(body).with_colspan(count(span));

        GridChild::Item(GridItem::Cell(Packed::new(cell)))
    });

    GridElem::new(cells.collect())
        .with_columns(TrackSizings(vec![share(1.0); COLUMNS].into()))
        .with_column_gutter(TrackSizings([points(COLUMN_GAP).into()].into_iter().collect()))
        .pack()
}

/// Splits blocks into lines of at most twelve columns.
fn into_lines(blocks: &[Block]) -> impl Iterator<Item = &[Block]> {
    let mut used = 0;

    blocks.chunk_by(move |before, block| {
        if used == 0 {
            used = width(before);
        }
        used += width(block);
        let fits = used <= COLUMNS;
        if !fits {
            used = 0;
        }
        fits
    })
}

fn width(block: &Block) -> usize {
    block.width.unwrap_or(COLUMNS)
}

fn page_break() -> Content {
    ColbreakElem::new().with_weak(true).pack()
}

fn block_content(block: &Block, at: Context) -> Content {
    match &block.kind {
        BlockKind::Field(content) => field(content, at),
    }
}

pub struct HeadingLook {
    pub weight: FontWeight,
    pub above: f64,
    pub below: f64,
}

impl Default for HeadingLook {
    fn default() -> Self {
        Self {
            weight: MEDIUM,
            above: GAP_BETWEEN,
            below: GAP_BETWEEN,
        }
    }
}

/// A heading that looks like the level that the app chose. PDF/UA allows no empty headings.
pub fn heading(level: usize, body: Content, look: HeadingLook, at: Context) -> Content {
    if body.plain_text().trim().is_empty() {
        return Content::empty();
    }

    let body = body
        .sized(heading_size(level))
        .weighted(look.weight)
        .set(TextElem::tracking, Length::zero())
        .set(ParElem::leading, parts_of_the_size(HEADING_LEADING));

    heading_element(level, body, look.above, look.below, at)
}

/// A heading with no look of its own.
fn heading_element(level: usize, body: Content, above: f64, below: f64, at: Context) -> Content {
    let mut styles = Styles::new();
    styles.set(BlockElem::above, spacing(above));
    styles.set(BlockElem::below, spacing(below));
    styles.set(BlockElem::sticky, true);
    // Typst has its own styles for headings, which only a rule for headings can replace
    let selector = Selector::Elem(HeadingElem::ELEM, None);
    let rule = Recipe::new(Some(selector), Transformation::Style(styles), Span::detached());

    HeadingElem::new(body)
        .with_level(Custom(at.outline.add(level)))
        .pack()
        .styled(rule)
}

fn count(value: usize) -> NonZeroUsize {
    NonZeroUsize::new(value).unwrap_or(NonZeroUsize::MIN)
}
