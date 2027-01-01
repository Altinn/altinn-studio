//! What a document consists of besides answers and tables. Typst decides where on the pages it goes.

use std::num::NonZeroUsize;

use typst::{
    foundations::{Content, NativeElement, Packed, Recipe, Selector, Smart::Custom, Styles, Transformation},
    layout::{
        Alignment, BlockElem, ColbreakElem, GridCell, GridChild, GridElem, GridItem, HAlignment, Length, Sides, Sizing,
        TrackSizings,
    },
    model::{HeadingElem, ParElem},
    syntax::Span,
    text::{FontWeight, TextElem},
    visualize::ImageElem,
};

use crate::{
    answers::field,
    context::Context,
    document::{self, Block, BlockKind, Fact, File, Group, GroupKind, Image, Notice, Rows},
    elements::{self, *},
    images::shown_image,
    look::{self, *},
    rich_text::{Flow, RichText, rich_text, text_with_link},
    tables::table,
    words::{lines, text},
};

const COLUMNS: usize = 12;
pub const COLUMN_GAP: f64 = 12.0;

pub fn blocks(blocks: &[Block], at: Context) -> Content {
    let page_break = first_line_breaks(blocks).then(page_break);

    join([page_break, Some(blocks_in_group(blocks, at))])
}

/// The blocks of a group, where a page break before the first one is before the group's title instead.
fn blocks_in_group(blocks: &[Block], at: Context) -> Content {
    let mut content = Vec::new();
    for (index, line) in into_lines(blocks).enumerate() {
        if index > 0 && line.iter().any(starts_with_break) {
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
    let columns = GridElem::new(cells.collect())
        .with_columns(TrackSizings(vec![share(1.0); COLUMNS].into()))
        .with_column_gutter(TrackSizings([points(COLUMN_GAP).into()].into_iter().collect()))
        .pack();
    if line.iter().all(|block| is_only_room(block) || is_heading(block, at)) {
        // Typst keeps a heading with what is below it, but not the grid that it is in
        return block(columns).with_sticky(true).pack();
    }

    columns
}

/// Splits blocks into lines of at most twelve columns, without those that have nothing to show.
fn into_lines(blocks: &[Block]) -> impl Iterator<Item = &[Block]> {
    let mut used = 0;
    let lines = blocks.chunk_by(move |before, block| {
        if used == 0 {
            used = width(before);
        }
        used += width(block);
        let fits = used <= COLUMNS;
        if !fits {
            used = 0;
        }
        fits
    });

    lines.filter(|line| !line.iter().all(is_only_room))
}

fn width(block: &Block) -> usize {
    block.width.unwrap_or(COLUMNS)
}

/// Whether the block only keeps others beside it in their place.
fn is_only_room(block: &Block) -> bool {
    block.width.is_some() && matches!(&block.kind, BlockKind::Text { content } if content.is_empty())
}

fn is_heading(block: &Block, at: Context) -> bool {
    match &block.kind {
        BlockKind::Heading { .. } => true,
        BlockKind::Text { content } => at.cell.is_none() && RichText::parse(content).heading_level().is_some(),
        _ => false,
    }
}

fn page_break() -> Content {
    ColbreakElem::new().with_weak(true).pack()
}

/// Whether the block, or the first one in it, is to start on a new page. A title goes with what is below it.
fn starts_with_break(block: &Block) -> bool {
    let is_first_in_group = || match &block.kind {
        BlockKind::Group(group) => first_line_breaks(&group.blocks),
        _ => false,
    };

    block.break_before || is_first_in_group()
}

fn first_line_breaks(blocks: &[Block]) -> bool {
    into_lines(blocks)
        .next()
        .is_some_and(|line| line.iter().any(starts_with_break))
}

fn block_content(block: &Block, at: Context) -> Content {
    match &block.kind {
        BlockKind::Heading { level, content } => title(content, *level, HeadingLook::default(), at),
        BlockKind::Text { content } => text_block(&RichText::parse(content), at),
        BlockKind::Html { content } => text_of_its_own(&RichText::parse_html(content), at),
        BlockKind::Link { content, address } => elements::block(text_with_link(content, address, at)).pack(),
        BlockKind::Divider {} => separator(Line::solid(0.75, LINE)),
        BlockKind::Notice(content) => {
            let is_in_group = at.is_in_group || block.width.is_some();

            notice(content, Context { is_in_group, ..at })
        }
        BlockKind::Field(content) => field(content, at),
        BlockKind::Attachment { name, is_link } => attachment(name, *is_link, at),
        BlockKind::Signature { signer, time } => signature(signer, time, at),
        BlockKind::Facts {
            items,
            has_strong_values,
        } => facts(items, *has_strong_values, at),
        BlockKind::Group(content) => group(content, at),
        BlockKind::Rows(content) => rows(content, at),
        BlockKind::Table(content) => table(content, at),
        BlockKind::Image(content) => image_block(content, at),
    }
}

pub struct HeadingLook {
    /// Without a size, it is that of its level.
    pub size: Option<f64>,
    pub weight: FontWeight,
    pub above: f64,
    pub below: f64,
}

impl Default for HeadingLook {
    fn default() -> Self {
        Self {
            size: None,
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

    let size = look.size.unwrap_or_else(|| heading_size(level));
    let mut body = body
        .sized(size)
        .weighted(look.weight)
        .set(TextElem::tracking, Length::zero());
    if look.size.is_none() {
        body = body.set(ParElem::leading, parts_of_the_size(HEADING_LEADING));
    }

    heading_element(level, body, look.above, look.below, at)
}

/// A heading with no look of its own.
fn heading_element(level: usize, body: Content, above: f64, below: f64, at: Context) -> Content {
    if at.is_in_header_row() {
        // It is repeated on the next pages, and so would its bookmark be
        return block(body)
            .with_sticky(true)
            .with_above(spacing(above))
            .with_below(spacing(below))
            .pack();
    }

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

/// A heading from a text of the app's. When that is a heading in Markdown, it looks like one of its own level.
fn title(source: &str, level: usize, look: HeadingLook, at: Context) -> Content {
    let source = RichText::parse(source);
    let (level, look) = match source.heading_level() {
        Some(level) => {
            let own_look = HeadingLook {
                size: None,
                weight: MEDIUM,
                ..look
            };

            (level, own_look)
        }
        None => (level, look),
    };
    let size = look.size.unwrap_or_else(|| heading_size(level));

    heading(level, source.show(Flow::Inline, at.in_heading(size)), look, at)
}

/// The title and the help text of what is below them.
pub fn title_with_description(
    source: Option<&str>,
    help: Option<&str>,
    level: usize,
    look: HeadingLook,
    at: Context,
) -> Content {
    let below = look.below;
    let title = source.map(|source| {
        let below = if help.is_some() { GAP_WITHIN } else { below };

        title(source, level, HeadingLook { below, ..look }, at)
    });

    join([title, help.map(|help| description(help, below, at))])
}

pub fn description(source: &str, below: f64, at: Context) -> Content {
    in_short_lines(&RichText::parse(source), SMALL_SIZE, at)
        .with_sticky(true)
        .with_above(spacing(GAP_WITHIN))
        .with_below(spacing(below))
        .pack()
}

/// Text in lines that are at most as long as is easy to read.
fn in_short_lines(source: &RichText, size: f64, at: Context) -> BlockElem {
    let longest = LINE_LENGTH * size;
    let (line_width, width) = if at.line_width > longest {
        (longest, points(longest).into())
    } else {
        (at.line_width, full_width())
    };
    let text = source.show(Flow::Block, at.with_width(line_width).with_size(size));

    block(text.sized(size)).with_width(Custom(width))
}

fn text_block(source: &RichText, at: Context) -> Content {
    match source.heading_level() {
        Some(level) if at.cell.is_none() => {
            let body = source.show(Flow::Inline, at.in_heading(heading_size(level)));

            heading(level, body, HeadingLook::default(), at)
        }
        _ => text_of_its_own(source, at),
    }
}

fn text_of_its_own(source: &RichText, at: Context) -> Content {
    if at.cell.is_none() {
        return in_short_lines(source, SMALL_SIZE, at).pack();
    }

    // It has the size of the table's text, and a help text is close to it
    block_of_text(source.show(Flow::Block, at), at)
        .with_below(spacing(GAP_TIGHT))
        .pack()
}

pub fn block_of_text(text: Content, at: Context) -> BlockElem {
    if at.cell.is_some_and(|cell| cell.is_single_text) {
        block_in_cell(text)
    } else {
        block(text)
    }
}

fn attachment(name: &str, is_link: bool, at: Context) -> Content {
    const ICON: f64 = 16.0;
    const GAP: f64 = 4.0;

    let shown = text(name, at.narrower(ICON + GAP).with_size(SMALL_SIZE));
    let icon = icon(file_icon(name), ICON, if is_link { LINK } else { TEXT });

    block(centered_columns([icon, shown], GAP).sized(SMALL_SIZE))
        .with_above(spacing(GAP_WITHIN))
        .with_below(spacing(GAP_WITHIN))
        .pack()
}

fn signature(signer: &str, time: &str, at: Context) -> Content {
    let at = at.with_size(SMALL_SIZE);
    let line = block(divider(Line::dashed(LINE)))
        .with_above(spacing(GAP_TIGHT))
        .with_below(spacing(GAP_TIGHT));
    let content = [
        text(signer, at),
        line.pack(),
        text(time, at).emph().colored(SUBTLE_TEXT),
    ];

    wide_block(Content::sequence(content).sized(SMALL_SIZE))
        .with_breakable(false)
        .pack()
}

fn facts(facts: &[Fact], has_strong_values: bool, at: Context) -> Content {
    const GAP: f64 = 18.0;

    // What is known about the form stands apart from the form itself
    let (weight, gap) = if has_strong_values {
        (SEMIBOLD, GAP_BETWEEN)
    } else {
        (REGULAR, 2.0 * GAP_BETWEEN)
    };
    // Each column has at least half of the line when it needs it
    let at = at.with_width((at.line_width - GAP) / 2.0).with_size(SMALL_SIZE);
    let cells = facts.iter().flat_map(|fact| {
        let name = Content::sequence([text(&fact.name, at), TextElem::packed(":")]);

        [name, lines(&fact.value, at).weighted(weight)]
    });
    let facts = columns([Sizing::Auto, Sizing::Auto], GAP, cells)
        .with_row_gutter(TrackSizings([points(GAP_WITHIN).into()].into_iter().collect()));

    block(facts.pack())
        .with_above(spacing(gap))
        .with_below(spacing(gap))
        .pack()
        .sized(SMALL_SIZE)
}

fn notice(notice: &Notice, at: Context) -> Content {
    const INSET: f64 = 11.0;
    const ICON_GAP: f64 = 6.0;

    let look = look::notice(notice.kind, at.is_in_group);
    let severity = severity(&notice.severity);
    let icon_width = if notice.has_no_icon {
        0.0
    } else {
        look.icon_size + ICON_GAP
    };
    let at = at.narrower(2.0 * INSET + icon_width);

    let outline = at.outline.of_part();
    let title = notice.title.as_ref().map(|title| {
        let at = Context {
            outline: &outline,
            ..at
        };

        if look.is_alert {
            // It has no headings, lists or paragraphs of its own
            let title = rich_text(title, Flow::Inline, at.with_size(look.title_size));

            notice_title(title.sized(look.title_size))
        } else {
            panel_title(title, look.title_size, at)
        }
    });
    let outline = outline.of_part();
    let text = notice.content.as_ref().map(|content| {
        let link_color = if look.is_alert {
            severity.filled_icon_color
        } else {
            at.link_color
        };
        let at = Context {
            outline: &outline,
            link_color,
            ..at
        };

        in_short_lines(&RichText::parse(content), TEXT_SIZE, at)
            .with_above(spacing(GAP_WITHIN))
            .pack()
    });

    let mut content = join([title, text]);
    if !notice.has_no_icon {
        let (drawing, color) = if look.is_alert {
            (severity.filled_icon, severity.filled_icon_color)
        } else {
            (severity.icon, severity.icon_color)
        };
        let icon = match at.alt(notice.icon_alt.as_deref()) {
            Some(alt) => drawn(drawing, look.icon_size, color, Some(&alt)),
            None => icon(drawing, look.icon_size, color),
        };
        content = columns([Sizing::Auto, share(1.0)], ICON_GAP, [icon, content]).pack();
    }

    let mut frame = wide_block(content)
        .with_inset(inset(INSET, 13.0))
        .with_fill(Some(severity.fill.paint()));
    if look.is_alert {
        frame = frame
            .with_stroke(border(Line::solid(0.75, severity.line)))
            .with_radius(corners());

        return whole(frame).pack().colored(severity.text);
    }

    whole(frame).pack()
}

/// The title of a Panel is a heading below the one that the Panel is under, when a heading can hold it.
fn panel_title(source: &str, size: f64, at: Context) -> Content {
    let source = RichText::parse(source);
    let level = source.heading_level();
    if level.is_none() && !source.is_paragraph() {
        return notice_title(source.show(Flow::Block, at.with_size(size)).sized(size));
    }

    let size = level.map_or(size, heading_size);
    let title = source.show(Flow::Inline, at.in_heading(size));
    if title.plain_text().trim().is_empty() {
        return notice_title(title.sized(size));
    }
    let title = title
        .sized(size)
        .set(ParElem::leading, parts_of_the_size(HEADING_LEADING));
    let title = if level.is_some() {
        title.set(TextElem::tracking, Length::zero())
    } else {
        title
    };

    heading_element(1, title.weighted(MEDIUM), GAP_WITHIN, GAP_WITHIN, at)
}

/// A title that is no heading.
fn notice_title(title: Content) -> Content {
    let title = title
        .weighted(MEDIUM)
        .set(ParElem::leading, parts_of_the_size(HEADING_LEADING));

    block(title).with_sticky(true).with_below(spacing(GAP_WITHIN)).pack()
}

fn image_block(image: &Image, at: Context) -> Content {
    let content = match &image.data {
        Some(data) => {
            let scale = image.scale.unwrap_or(1.0);
            let most_pixels = image.max_width.unwrap_or(f64::INFINITY);

            own_size_image(data, image.alt.as_deref(), scale, most_pixels, image.align, at).map(labeled)
        }
        None => image.alt.as_ref().map(|alt| block(lines(alt, at).emph()).pack()),
    };

    wide_block(content.unwrap_or_default()).pack()
}

/// An image with its own size, unless there is less room.
pub fn own_size_image(
    data: &File,
    alt: Option<&str>,
    scale: f64,
    most_pixels: f64,
    align: document::Alignment,
    at: Context,
) -> Option<Content> {
    let sized = |image: ImageElem, own_width: f64| {
        let width = (own_width * PIXEL).min(at.line_width) * scale;

        image.with_width(Custom(points(width.min(most_pixels * PIXEL)).into()))
    };
    let image = shown_image("An image", data, alt, at, sized)?;

    Some(image.aligned(Alignment::H(horizontal(align))))
}

fn group(group: &Group, at: Context) -> Content {
    let inset = group_inset(group.kind);
    let title_insets = match group.kind {
        // The title is outside
        GroupKind::Indented | GroupKind::Box => 0.0,
        _ => 2.0 * inset,
    };
    let look = HeadingLook {
        weight: group_title_weight(group.kind),
        ..HeadingLook::default()
    };
    let title = title_with_description(
        group.title.as_deref(),
        group.description.as_deref(),
        group.title_level.unwrap_or(STANDARD_LEVEL),
        look,
        at.narrower(title_insets),
    );

    let insets = match group.kind {
        // There is only a line on the left
        GroupKind::Indented => inset,
        _ => 2.0 * inset,
    };
    let inside = at.narrower(insets).in_group(group.kind);
    let body = match (&group.blocks[..], group.kind) {
        ([before @ .., last], GroupKind::GridAnswers) if at.summary == GroupKind::OldSummary => {
            let without_line = inside.in_group(GroupKind::OldSummaryWithoutLines);

            Content::sequence([
                blocks_in_group(before, inside),
                blocks_in_group(std::slice::from_ref(last), without_line),
            ])
        }
        (blocks, _) => blocks_in_group(blocks, inside),
    };

    framed(group.kind, title, body)
}

fn rows(rows: &Rows, at: Context) -> Content {
    let title = title_with_description(
        rows.title.as_deref(),
        rows.description.as_deref(),
        STANDARD_LEVEL,
        HeadingLook::default(),
        at,
    );
    let kind = if rows.is_nested {
        GroupKind::Outlined
    } else {
        GroupKind::Plain
    };
    let inside = at.narrower(2.0 * group_inset(kind)).in_group(kind);
    let items = rows.items.iter().enumerate().map(|(index, row)| {
        let row = blocks(row, inside);

        if index == 0 { row } else { below_line(row) }
    });
    let body = Content::sequence(items.collect::<Vec<_>>());

    Content::sequence([title, framed(kind, Content::empty(), body)])
}

/// Says where the title and the content of a group go.
fn framed(kind: GroupKind, title: Content, body: Content) -> Content {
    let both = |title, body| Content::sequence([title, body]);
    let inset_x = group_inset(kind);

    match kind {
        GroupKind::Outlined => wide_block(both(title, body))
            .with_inset(inset(inset_x, 11.0))
            .with_stroke(border(Line::dashed(STRONG_LINE)))
            .with_radius(corners())
            .pack(),
        GroupKind::Panel => wide_block(both(title, body))
            .with_inset(inset(inset_x, 13.0))
            .with_fill(Some(severity("info").fill.paint()))
            .pack(),
        GroupKind::Indented => {
            let line = Some(Some(Line::solid(1.5, INDENT_LINE).stroke()));
            let body = wide_block(body)
                .with_inset(Sides {
                    right: None,
                    ..inset(inset_x, 13.0)
                })
                .with_stroke(Sides {
                    left: line,
                    ..Sides::default()
                });

            both(title, body.pack())
        }
        GroupKind::Box => {
            let body = wide_block(body)
                .with_inset(inset(inset_x, 9.0))
                .with_stroke(border(Line::solid(1.5, BOX_LINE)));

            both(title, labeled(whole(body).pack()).spaced(GAP_TIGHT))
        }
        GroupKind::Accordion => {
            let line = Line::solid(0.75, LINE);
            let title = part(title)
                .with_inset(inset(inset_x, 13.5))
                .with_sticky(true)
                .with_stroke(line_below(line));
            let body = part(body.spaced(GAP_BETWEEN)).with_inset(inset(inset_x, 12.0));

            let frame = wide_block(both(title.pack(), body.pack()))
                .with_fill(Some(GRAY_FILL.paint()))
                .with_stroke(border(line))
                .with_radius(corners());

            whole(frame).pack()
        }
        GroupKind::Accordions => both(title, block(body.spaced(0.0)).pack()),
        GroupKind::Page => {
            let title = part(title.colored(TABLE_TEXT))
                .with_inset(inset(inset_x, 10.0))
                .with_sticky(true)
                .with_fill(Some(PAGE_FILL.paint()));
            let [side, top, bottom] = [inset_x, 11.0, GAP_BETWEEN].map(|value| Some(points(value).into()));
            let body = part(body).with_inset(Sides::new(side, top, side, bottom));

            let line = Some(Some(Line::solid(0.75, TABLE_LINE).stroke()));
            let frame = wide_block(both(title.pack(), body.pack())).with_stroke(Sides {
                top: line.clone(),
                bottom: line,
                ..Sides::default()
            });

            // There is no gap between one page and the next, only between them and other content
            whole(frame).with_above(spacing(0.0)).with_below(spacing(0.0)).pack()
        }
        _ => both(title, body),
    }
}

/// A part of a frame, right next to the other parts.
fn part(body: Content) -> BlockElem {
    wide_block(body).with_above(spacing(0.0)).with_below(spacing(0.0))
}

pub fn horizontal(alignment: document::Alignment) -> HAlignment {
    match alignment {
        document::Alignment::Start => HAlignment::Start,
        document::Alignment::Center => HAlignment::Center,
        document::Alignment::End => HAlignment::End,
    }
}

pub fn count(value: usize) -> NonZeroUsize {
    NonZeroUsize::new(value).unwrap_or(NonZeroUsize::MIN)
}
