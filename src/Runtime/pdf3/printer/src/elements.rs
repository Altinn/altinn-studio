//! Shorter ways to create the elements of Typst that the blocks consist of.

use typst::{
    foundations::{Content, NativeElement, Packed, Smart, Smart::Custom},
    layout::{
        BlockBody, BlockElem, Fr, GridCell, GridChild, GridElem, GridItem, Length, Ratio, Rel, Sides, Sizing, Spacing,
        TrackSizings,
    },
    model::ParbreakElem,
    text::{FontWeight, TextElem, TextSize},
    visualize::{LineElem, Stroke},
};

use crate::look::{Color, Line, parts_of_the_size, points};

/// What a set rule does in a template: a style for everything in the content that has none of its own.
pub trait Styled: Sized {
    fn sized(self, size: f64) -> Self;
    fn weighted(self, weight: FontWeight) -> Self;
    fn colored(self, color: Color) -> Self;
}

impl Styled for Content {
    fn sized(self, size: f64) -> Self {
        self.set(TextElem::size, TextSize(points(size)))
    }

    fn weighted(self, weight: FontWeight) -> Self {
        self.set(TextElem::weight, weight)
    }

    fn colored(self, color: Color) -> Self {
        self.set(TextElem::fill, color.paint())
    }
}

/// The parts that there are, after each other.
pub fn join(parts: impl IntoIterator<Item = Option<Content>>) -> Content {
    Content::sequence(parts.into_iter().flatten())
}

pub fn spacing(gap: f64) -> Smart<Spacing> {
    Custom(points(gap).into())
}

/// A gap that is a part of the size of the text.
pub fn parts_spacing(gap: f64) -> Smart<Spacing> {
    Custom(parts_of_the_size(gap).into())
}

pub fn block(body: Content) -> BlockElem {
    BlockElem::new().with_body(Some(BlockBody::Content(paragraphs(body))))
}

/// Makes paragraphs of the text that is in none. Typst does that itself where there is a paragraph break or a block beside the
/// text. Other text has no element of its own in the PDF, where a screen reader joins it with the text after it.
pub fn paragraphs(body: Content) -> Content {
    Content::sequence([body, ParbreakElem::shared().clone()])
}

/// A block that is as wide as there is room for.
pub fn wide_block(body: Content) -> BlockElem {
    block(body).with_width(Custom(full_width()))
}

pub fn full_width() -> Rel<Length> {
    Ratio::one().into()
}

pub fn inset(x: f64, y: f64) -> Sides<Option<Rel<Length>>> {
    let [x, y] = [x, y].map(|value| Some(points(value).into()));

    Sides::new(x, y, x, y)
}

/// A line around a block.
pub fn border(line: Line) -> Sides<Option<Option<Stroke>>> {
    Sides::splat(Some(Some(line.stroke())))
}

/// A line of its own across the page.
pub fn divider(line: Line) -> Content {
    horizontal(line).pack()
}

fn horizontal(line: Line) -> LineElem {
    LineElem::new().with_length(full_width()).with_stroke(line.stroke())
}

/// Blocks beside each other, in columns that are as wide as their content or share what is left.
pub fn columns(
    widths: impl IntoIterator<Item = Sizing>,
    gap: f64,
    cells: impl IntoIterator<Item = Content>,
) -> GridElem {
    let cells = cells
        .into_iter()
        .map(|cell| GridChild::Item(GridItem::Cell(Packed::new(GridCell::new(paragraphs(cell))))));

    GridElem::new(cells.collect())
        .with_columns(TrackSizings(widths.into_iter().collect()))
        .with_column_gutter(TrackSizings([points(gap).into()].into_iter().collect()))
}

/// Columns that are as wide as their content.
pub fn auto_columns(count: usize) -> TrackSizings {
    TrackSizings(vec![Sizing::Auto; count].into())
}

pub fn share(parts: f64) -> Sizing {
    Sizing::Fr(Fr::new(parts))
}
