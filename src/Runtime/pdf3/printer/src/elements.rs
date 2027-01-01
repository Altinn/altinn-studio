//! Shorter ways to create the elements of Typst that the blocks consist of.

use typst::{
    diag::SourceResult,
    engine::Engine,
    foundations::{Bytes, Content, Derived, NativeElement, Packed, SequenceElem, Smart, Smart::Custom, StyleChain},
    introspection::Locator,
    layout::{
        Alignment, BlockBody, BlockElem, Celled, Corners, Fr, Fragment, Frame, GridCell, GridChild, GridElem, GridItem,
        Length, Ratio, Regions, Rel, Sides, Size, Sizing, Spacing, TrackSizings,
    },
    loading::{DataSource, LoadSource, Loaded},
    model::ParbreakElem,
    pdf::ArtifactKind,
    syntax::Spanned,
    text::{FontWeight, TextElem, TextSize},
    visualize::{ImageElem, ImageFormat, LineElem, Stroke, VectorFormat},
};
use typst_layout::layout_fragment;

use crate::look::{Color, GAP_WITHIN, Line, RADIUS, STRONG_LINE, parts_of_the_size, points};

/// What a set rule does in a template: a style for everything in the content that has none of its own.
pub trait Styled: Sized {
    fn sized(self, size: f64) -> Self;
    fn weighted(self, weight: FontWeight) -> Self;
    fn colored(self, color: Color) -> Self;
    /// The space between the blocks in the content.
    fn spaced(self, gap: f64) -> Self;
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

    fn spaced(self, gap: f64) -> Self {
        self.set(BlockElem::above, spacing(gap))
            .set(BlockElem::below, spacing(gap))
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
    block_in_cell(paragraphs(body))
}

/// A block with the only text in a table cell, which is an element in the PDF itself. A form can have tens of thousands of
/// cells, and a paragraph in each would take more memory than there is.
pub fn block_in_cell(body: Content) -> BlockElem {
    BlockElem::new().with_body(Some(BlockBody::Content(body)))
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

/// A line under a block.
pub fn line_below(line: Line) -> Sides<Option<Option<Stroke>>> {
    Sides {
        bottom: Some(Some(line.stroke())),
        ..Sides::default()
    }
}

pub fn corners() -> Corners<Option<Rel<Length>>> {
    Corners::splat(Some(points(RADIUS).into()))
}

/// What a label is for, when it is more than text.
pub fn labeled(body: Content) -> Content {
    wide_block(body)
        .with_above(spacing(GAP_WITHIN))
        .with_below(spacing(GAP_WITHIN))
        .pack()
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

/// A line between two parts, which goes with the one below it. At the top of a page there is nothing to separate.
pub fn separator(line: Line) -> Content {
    BlockElem::multi_layouter(Packed::new(horizontal(line)), below_something)
        .with_sticky(true)
        .pack()
}

fn below_something(
    line: &Packed<LineElem>,
    engine: &mut Engine,
    locator: Locator,
    styles: StyleChain,
    regions: Regions,
) -> SourceResult<Fragment> {
    if is_at_top_of_page(regions) {
        return Ok(Fragment::frame(Frame::soft(Size::zero())));
    }

    layout_fragment(engine, &line.clone().pack(), locator, styles, regions)
}

/// One of several parts, with a line above it. The space around the line goes with it, and is not at the top of a page
/// either.
pub fn below_line(part: Content) -> Content {
    BlockElem::multi_layouter(Packed::new(SequenceElem::new(vec![part])), with_line_above).pack()
}

fn with_line_above(
    part: &Packed<SequenceElem>,
    engine: &mut Engine,
    locator: Locator,
    styles: StyleChain,
    regions: Regions,
) -> SourceResult<Fragment> {
    let mut content = part.clone().pack();
    if !is_at_top_of_page(regions) {
        let line = horizontal(Line::solid(0.75, STRONG_LINE)).pack();
        content = Content::sequence([block(line).with_sticky(true).pack(), content]);
    }

    layout_fragment(engine, &content, locator, styles, regions)
}

fn is_at_top_of_page(regions: Regions) -> bool {
    regions.size.y >= regions.full
}

/// Something that starts on the next page when it fits on one page there but not here, as the app's tables, answers and
/// boxes do.
pub fn whole<T: NativeElement>(element: T) -> BlockElem {
    BlockElem::multi_layouter(Packed::new(element), on_one_page)
}

fn on_one_page<T: NativeElement>(
    element: &Packed<T>,
    engine: &mut Engine,
    locator: Locator,
    styles: StyleChain,
    regions: Regions,
) -> SourceResult<Fragment> {
    /// The part of a page that may hold only headings, which must not be left alone on it.
    const HEADINGS: f64 = 0.25;

    let content = element.clone().pack();
    let split = layout_fragment(engine, &content, locator.relayout(), styles, regions)?;
    let used = regions.full - regions.size.y;
    // What takes more than two pages does not fit on one
    if split.len() != 2 || used < regions.full * HEADINGS {
        return Ok(split);
    }

    let mut next_page = regions;
    next_page.next();
    // A grid lays out its cells a second time with only as many pages as they took the first time, and Typst squeezes what
    // there is no room for together on the last one
    next_page.last = Some(next_page.full);
    let whole = layout_fragment(engine, &content, locator, styles, next_page)?;
    if whole.len() > 1 {
        return Ok(split);
    }

    // Typst moves a block to the next page, with the headings above it, when its first part is empty
    let nothing_here = Frame::soft(Size::zero());
    Ok(Fragment::frames([nothing_here].into_iter().chain(whole).collect()))
}

pub fn centered_columns(cells: impl IntoIterator<Item = Content>, gap: f64) -> Content {
    columns([Sizing::Auto, Sizing::Auto], gap, cells)
        .with_align(Celled::Value(Custom(Alignment::HORIZON)))
        .pack()
}

/// Columns that are as wide as their content.
pub fn auto_columns(count: usize) -> TrackSizings {
    TrackSizings(vec![Sizing::Auto; count].into())
}

pub fn share(parts: f64) -> Sizing {
    Sizing::Fr(Fr::new(parts))
}

/// An image in a format that is known, since Typst only looks for the format of a drawing at the start of it.
pub fn image(data: Bytes, format: ImageFormat, alt: Option<&str>) -> ImageElem {
    let loaded = Loaded::new(Spanned::detached(LoadSource::Bytes), data.clone());

    ImageElem::new(Derived::new(DataSource::Bytes(data), loaded))
        .with_format(Custom(format))
        .with_alt(alt.map(Into::into))
}

/// The text beside an icon says the same, so a screen reader has no use for it.
pub fn icon(drawing: &str, size: f64, color: Color) -> Content {
    decoration(drawn(drawing, size, color, None))
}

/// A drawing in a color, with what it says to a screen reader.
pub fn drawn(drawing: &str, size: f64, color: Color, alt: Option<&str>) -> Content {
    let drawing = drawing.replace("currentColor", &color.hex());

    image(Bytes::from_string(drawing), VectorFormat::Svg.into(), alt)
        .with_height(points(size).into())
        .pack()
}

/// Something that a screen reader skips.
pub fn decoration(content: Content) -> Content {
    content.artifact(ArtifactKind::Other)
}
