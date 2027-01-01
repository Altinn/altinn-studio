//! The app's texts, which are Markdown with HTML in it.

use std::{num::NonZeroUsize, ops::ControlFlow};

use comrak::Options;
use ego_tree::{NodeRef, iter::Edge};
use scraper::{ElementRef, Html, Node};
use typst::{
    foundations::{Content, NativeElement, Packed, Smart, Smart::Custom},
    layout::{Alignment, BlockElem, Celled, Sides},
    model::{
        Destination, EnumElem, EnumItem, LinkElem, LinkTarget, ListElem, ListItem, Numbering, ParElem, QuoteElem,
        TableCell, TableChild, TableElem, TableItem, Url,
    },
    text::{LinebreakElem, SpaceElem, StrikeElem, SubElem, SuperElem, TextSize},
};

use crate::{
    blocks::{HeadingLook, heading},
    context::Context,
    elements::{Styled, auto_columns, block, divider, inset, join, paragraphs, parts_spacing, wide_block},
    look::{LEADING, LINE, LIST_INDENT, Line, TEXT_SIZE, heading_size, parts_of_the_size, points},
    words,
};

const HEADINGS: [&str; 6] = ["h1", "h2", "h3", "h4", "h5", "h6"];

/// Where a text is. A text in a line, or that is a heading itself, has no headings, lists or paragraphs of its own.
#[derive(Clone, Copy, PartialEq)]
pub enum Flow {
    Block,
    Inline,
}

/// A text of the app's that has been parsed.
pub struct RichText(Html);

impl RichText {
    /// Parses the text as the apps' frontend does: Markdown to HTML to elements.
    pub fn parse(source: &str) -> Self {
        let mut options = Options::default();
        options.extension.autolink = true;
        options.extension.strikethrough = true;
        options.extension.table = true;
        // The apps' own HTML. Only the elements below are shown.
        options.render.r#unsafe = true;

        Self::parse_html(comrak::markdown_to_html(source, &options).trim())
    }

    /// Parses a web page, which the app shows in a frame. Its styles are left out, as other styles in texts are.
    pub fn parse_html(source: &str) -> Self {
        Self(Html::parse_fragment(source))
    }

    /// The only element in the text, when there is nothing else in it.
    fn only_element(&self) -> Option<ElementRef<'_>> {
        let mut nodes = self.0.root_element().children().filter(|node| !is_empty(*node));
        let only = nodes.next().filter(|_| nodes.next().is_none())?;

        ElementRef::wrap(only)
    }

    pub fn is_paragraph(&self) -> bool {
        self.only_element().is_some_and(is_paragraph)
    }

    /// The level of a text that is nothing but a heading, such as "### Vedlegg".
    pub fn heading_level(&self) -> Option<usize> {
        self.only_element().and_then(heading_level)
    }

    pub fn show(&self, flow: Flow, at: Context) -> Content {
        let place = Place {
            at,
            flow,
            level: 0,
            is_struck: false,
        };

        // The spaces around it are no part of a title or a label, and neither is the kind of element
        let is_only_text =
            |element: &ElementRef| is_paragraph(*element) || flow == Flow::Inline && heading_level(*element).is_some();

        place.children(
            self.only_element()
                .filter(is_only_text)
                .unwrap_or(self.0.root_element()),
        )
    }
}

/// A text of the app's.
pub fn rich_text(source: &str, flow: Flow, at: Context) -> Content {
    RichText::parse(source).show(flow, at)
}

fn elements<'a>(parent: ElementRef<'a>) -> impl Iterator<Item = ElementRef<'a>> {
    parent.children().filter_map(ElementRef::wrap)
}

fn name(element: ElementRef<'_>) -> &str {
    element.value().name()
}

/// The spaces that HTML makes one of, and leaves out where a paragraph starts and ends.
fn is_space(character: char) -> bool {
    matches!(character, ' ' | '\t' | '\r' | '\n')
}

/// Whether a browser shows nothing for it, not even an empty line.
fn is_empty(node: NodeRef<Node>) -> bool {
    node.descendants().all(|node| match node.value() {
        Node::Text(text) => text.chars().all(is_space),
        Node::Element(element) => !matches!(element.name(), "br" | "hr" | "img"),
        _ => true,
    })
}

/// Whether it is an item of a list with something in it.
fn is_item(node: NodeRef<Node>) -> bool {
    ElementRef::wrap(node).is_some_and(|element| name(element) == "li") && !is_empty(node)
}

/// What a list has before its first item, and its items with what is between them. Line breaks around the former are left
/// out.
fn parts_of_list<'a>(list: ElementRef<'a>) -> (Vec<NodeRef<'a, Node>>, Vec<NodeRef<'a, Node>>) {
    let is_break = |node: NodeRef<Node>| node.value().as_element().is_some_and(|element| element.name() == "br");
    let is_shown = |node: &NodeRef<Node>| !is_empty(*node) && !is_break(*node);
    let mut before: Vec<_> = list.children().collect();
    let first = before.iter().position(|node| is_item(*node)).unwrap_or(before.len());
    let items = before.split_off(first);
    before.truncate(before.iter().rposition(is_shown).map_or(0, |last| last + 1));
    before.drain(..before.iter().position(is_shown).unwrap_or(0));

    (before, items)
}

fn is_paragraph(element: ElementRef<'_>) -> bool {
    name(element) == "p"
}

/// The level of a heading.
fn heading_level(element: ElementRef<'_>) -> Option<usize> {
    let index = HEADINGS.iter().position(|tag| *tag == name(element))?;

    Some(index + 1)
}

/// The number that a list starts at, and how its numbers look.
fn numbers(list: ElementRef) -> (Option<u64>, Numbering) {
    /// Browsers write larger ones, and 0, with ordinary digits. Typst writes one letter for each million.
    const MOST_ROMAN: u64 = 3999;

    let start = list.attr("start").and_then(whole_number);
    let numbers = elements(list).filter_map(|item| whole_number(item.attr("value")?));
    let (first, last) = numbers
        .chain(start)
        .fold((1, 1), |(first, last), number| (first.min(number), last.max(number)));
    let last = last + elements(list).count() as u64 - 1;
    let pattern = match list.attr("type") {
        Some(kind @ ("A" | "a")) if first > 0 => format!("{kind}."),
        Some(kind @ ("I" | "i")) if first > 0 && last <= MOST_ROMAN => format!("{kind}."),
        _ => "1.".into(),
    };

    (start, Numbering::Pattern(pattern.parse().expect("it is a pattern")))
}

/// The address with only the characters that one can have in a PDF. The others are written as browsers send them.
fn encoded(address: &str) -> String {
    let mut encoded = String::new();
    for byte in address.bytes() {
        if byte.is_ascii_graphic() {
            encoded.push(byte.into());
        } else {
            encoded.push_str(&format!("%{byte:02X}"));
        }
    }

    encoded
}

/// Reads a number as HTML does: what is after the digits does not count, and neither does a number of more than 32 bits.
fn whole_number(text: &str) -> Option<u64> {
    let text = text.trim_start_matches(is_space);
    let text = text.strip_prefix('+').unwrap_or(text);
    let digits = text.split(|character: char| !character.is_ascii_digit()).next()?;

    digits.parse::<i32>().ok()?.try_into().ok()
}

/// The cells of each row, also when the rows are in a head or a body.
fn table_rows(table: ElementRef) -> Vec<Vec<ElementRef>> {
    let rows = elements(table).flat_map(|child| match name(child) {
        "tr" => vec![elements(child).collect()],
        "thead" | "tbody" | "tfoot" => table_rows(child),
        _ => Vec::new(),
    });

    rows.collect()
}

fn column_span(cell: ElementRef) -> NonZeroUsize {
    /// The limit in HTML.
    const MOST: NonZeroUsize = NonZeroUsize::new(1000).unwrap();

    let span = cell.attr("colspan").and_then(|span| span.parse().ok());
    span.unwrap_or(NonZeroUsize::MIN).min(MOST)
}

/// The words in the element, with a space where elements meet. Users can write more elements in each other than there is
/// room for on the stack, so this does not call itself.
fn words_in(element: ElementRef) -> String {
    let mut words = String::new();
    let mut hidden = 0;
    for edge in element.traverse() {
        match edge {
            Edge::Open(node) if is_hidden(node) => hidden += 1,
            Edge::Close(node) if is_hidden(node) => hidden -= 1,
            Edge::Open(node) if hidden == 0 => match node.value() {
                Node::Text(text) => words.push_str(text),
                Node::Element(_) => words.push(' '),
                _ => {}
            },
            Edge::Close(node) if node.value().is_element() => words.push(' '),
            _ => {}
        }
    }

    words
}

/// Whether browsers keep the element apart from what is beside it, besides headings.
fn is_part(tag: &str) -> bool {
    matches!(
        tag,
        "blockquote" | "dd" | "div" | "dt" | "li" | "p" | "td" | "th" | "tr"
    )
}

/// Whether browsers show nothing of what is in it.
fn is_hidden(node: NodeRef<Node>) -> bool {
    let is_hidden = |tag: &str| matches!(tag, "script" | "style" | "template" | "title");

    node.value()
        .as_element()
        .is_some_and(|element| is_hidden(element.name()))
}

/// Whether there is a line through some of the text.
fn has_line_through(body: &Content) -> bool {
    let is_through = |part: Content| {
        if part.is::<StrikeElem>() {
            ControlFlow::Break(())
        } else {
            ControlFlow::Continue(())
        }
    };

    body.traverse(&mut { is_through }).is_break()
}

/// Where in a text an element is.
#[derive(Clone, Copy)]
struct Place<'a> {
    at: Context<'a>,
    flow: Flow,
    /// How many elements of the text the place is inside.
    level: usize,
    /// Whether there is a line through the text.
    is_struck: bool,
}

impl Place<'_> {
    fn narrower(self, by: f64) -> Self {
        Self {
            at: self.at.narrower(by),
            ..self
        }
    }

    fn in_heading(self, level: usize) -> Self {
        Self {
            at: self.at.in_heading(heading_size(level)),
            flow: Flow::Inline,
            ..self
        }
    }

    fn text(self, text: &str) -> Content {
        words::text(text, self.at)
    }

    fn children(self, parent: ElementRef) -> Content {
        self.nodes(&parent.children().collect::<Vec<_>>())
    }

    /// Items beside each other are a list, also when the app has not written one around them.
    fn nodes(self, nodes: &[NodeRef<Node>]) -> Content {
        let can_be_in_list = |node: NodeRef<Node>| is_item(node) || is_empty(node);
        let parts = nodes.chunk_by(|before, after| can_be_in_list(*before) && can_be_in_list(*after));
        let parts = parts.map(|part| {
            if self.flow == Flow::Block && part.iter().any(|node| is_item(*node)) {
                // Only a real list has room below it
                self.bullets(part).set(BlockElem::below, parts_spacing(LEADING))
            } else {
                Content::sequence(part.iter().map(|node| self.node(*node)).collect::<Vec<_>>())
            }
        });

        Content::sequence(parts.collect::<Vec<_>>())
    }

    fn node(self, node: NodeRef<Node>) -> Content {
        match node.value() {
            Node::Text(text) => self.words(text),
            _ => ElementRef::wrap(node).map_or_else(Content::empty, |element| self.element(element)),
        }
    }

    fn element(self, element: ElementRef) -> Content {
        /// Typst refuses a document with about 60 of its elements in each other, where a quotation in a text is four of them.
        /// Users can write a row of ">" in what the app shows in a text.
        const MOST_LEVELS: usize = 8;

        if self.level == MOST_LEVELS {
            return self.words(&words_in(element));
        }

        let inside = Self {
            level: self.level + 1,
            ..self
        };
        inside.formatted(element)
    }

    fn formatted(self, element: ElementRef) -> Content {
        /// How far the explanations in a list of terms are indented.
        const INDENT: f64 = 30.0;
        /// How far a text in a list that is no item is indented, which is as far as the text after a bullet.
        const TEXT_INDENT: f64 = 11.0;

        let tag = name(element);
        match tag {
            "ul" | "ol" if self.flow == Flow::Inline => return self.list_in_line(element),
            "ul" | "ol" => {
                let (before, items) = parts_of_list(element);
                let before = (!before.is_empty()).then(|| {
                    let text = self.narrower(TEXT_INDENT).nodes(&before);

                    indented(text, TEXT_INDENT)
                });
                let items = (!items.is_empty()).then(|| match tag {
                    "ul" => self.bullets(&items),
                    _ => self.numbered(element, &items),
                });

                return match (before, items) {
                    // The items are as close to the text as to each other
                    (Some(before), Some(items)) => {
                        Content::sequence([before, block(items).with_above(parts_spacing(LEADING)).pack()])
                    }
                    (Some(part), None) | (None, Some(part)) => part,
                    // Browsers show an empty list as a gap, and apps use it for that
                    (None, None) => line(Content::empty()),
                };
            }
            "table" if self.flow == Flow::Block => return self.table_in_text(element),
            // The service has no access to images, so it shows what they are of
            "img" => return self.text(element.attr("alt").unwrap_or_default()).emph(),
            "br" => return LinebreakElem::shared().clone(),
            _ if is_hidden(*element) => return Content::empty(),
            "p" | "div" | "li" | "dt" | "dd" if is_empty(*element) => return Content::empty(),
            _ => {}
        }

        let is_struck = matches!(tag, "s" | "del");
        let inside = Self {
            is_struck: self.is_struck || is_struck,
            ..self
        };
        let level = heading_level(element);
        let body = match (level, tag) {
            (Some(level), _) => inside.in_heading(level).children(element),
            (_, "dd") => inside.narrower(INDENT).children(element),
            // Typst moves both its edges by the size of the text
            (_, "blockquote") => inside.narrower(2.0 * self.at.text_size).children(element),
            _ => inside.children(element),
        };
        if self.flow == Flow::Inline && (level.is_some() || is_part(tag)) {
            return Content::sequence([
                space(element.prev_sibling().is_some()),
                body,
                space(element.next_sibling().is_some()),
            ]);
        }
        if let Some(level) = level {
            // Browsers have the text right below a heading in it
            let gap = TEXT_SIZE * LEADING;
            let look = HeadingLook {
                above: gap,
                below: gap,
                ..HeadingLook::default()
            };

            return heading(level, body, look, self.at);
        }
        match tag {
            "a" => link(element.attr("href").unwrap_or_default(), body, self.is_struck, self.at),
            "b" | "strong" => body.strong(),
            "i" | "em" => body.emph(),
            "u" | "ins" => underlined(body, self.is_struck),
            _ if is_struck => StrikeElem::new(body).pack(),
            "sub" => SubElem::new(body)
                .with_typographic(false)
                .with_size(Custom(small_print()))
                .pack(),
            "sup" => SuperElem::new(body)
                .with_typographic(false)
                .with_size(Custom(small_print()))
                .pack(),
            "q" => {
                let [before, after] = if self.at.shared.is_english {
                    ["“", "”"]
                } else {
                    ["«", "»"]
                };

                Content::sequence([self.text(before), body, self.text(after)])
            }
            _ if self.flow == Flow::Inline => body,
            "p" => ParElem::new(body).pack(),
            "div" | "dt" => line(body),
            "dd" => indented(body, INDENT),
            "center" => line(wide_block(body.aligned(Alignment::CENTER)).pack()),
            "blockquote" => QuoteElem::new(paragraphs(body)).with_block(true).pack(),
            "hr" => divider(Line::solid(0.75, LINE)),
            "th" => body.strong(),
            _ => body,
        }
    }

    fn bullets(self, items: &[NodeRef<Node>]) -> Content {
        let items = self.items(items).into_iter();

        ListElem::new(items.map(|(_, body)| Packed::new(ListItem::new(body))).collect()).pack()
    }

    fn numbered(self, list: ElementRef, items: &[NodeRef<Node>]) -> Content {
        let (start, numbering) = numbers(list);
        let items = self
            .items(items)
            .into_iter()
            .map(|(number, body)| Packed::new(EnumItem::new(body).with_number(number.map_or(Smart::Auto, Custom))));

        EnumElem::new(items.collect())
            .with_start(start.map_or(Smart::Auto, Custom))
            .with_numbering(numbering)
            .with_reversed(list.attr("reversed").is_some())
            .pack()
    }

    /// The items of a list, with the numbers that some of them have. What the app has written between the items belongs to
    /// the one above, which is where browsers show it.
    fn items(self, nodes: &[NodeRef<Node>]) -> Vec<(Option<u64>, Content)> {
        let mut items: Vec<(Option<u64>, Content)> = Vec::new();
        let mut is_between = false;
        let place = self.narrower(LIST_INDENT);
        for node in nodes.iter().copied().filter(|node| !is_empty(*node)) {
            let item = ElementRef::wrap(node).filter(|element| name(*element) == "li");
            let body = match item {
                Some(item) => place.children(item),
                None => place.node(node),
            };
            match items.last_mut() {
                Some((_, above)) if item.is_none() => {
                    let line_break = (!is_between).then(|| LinebreakElem::shared().clone());

                    *above = join([Some(above.clone()), line_break, Some(body)]);
                }
                _ => {
                    let number = item.and_then(|item| whole_number(item.attr("value")?));

                    items.push((number, body));
                }
            }
            is_between = item.is_none();
        }

        items
    }

    /// A list where there is no room for one, such as in a title that starts with a number, which is a list in Markdown.
    fn list_in_line(self, list: ElementRef) -> Content {
        let (start, numbering) = numbers(list);
        let is_numbered = name(list) == "ol";
        let (before, items) = parts_of_list(list);
        let mut number = start.unwrap_or(1);
        let mut is_between = false;
        let mut lines = Vec::new();
        if !before.is_empty() {
            lines.push(self.nodes(&before));
        }
        for node in items.into_iter().filter(|node| !is_empty(*node)) {
            let starts_line = is_item(node) || !is_between;
            if starts_line && !lines.is_empty() {
                lines.push(LinebreakElem::shared().clone());
            }
            if is_item(node) {
                let marker = match &numbering {
                    Numbering::Pattern(pattern) if is_numbered => pattern.apply(None, &[number]).unwrap_or_default(),
                    _ => "•".into(),
                };
                lines.extend([self.text(&marker), SpaceElem::shared().clone()]);
                number += 1;
            }
            lines.push(self.node(node));
            is_between = !is_item(node);
        }

        Content::sequence(lines)
    }

    fn table_in_text(self, table: ElementRef) -> Content {
        const INSET: f64 = 2.0;

        let rows = table_rows(table);
        let widths = rows
            .iter()
            .map(|row| row.iter().map(|cell| column_span(*cell).get()).sum::<usize>());
        let columns = widths.max().unwrap_or_default().max(1);
        // Each column has at least its part of the line when it needs it
        let at = self.at.with_width(self.at.line_width / columns as f64 - 2.0 * INSET);
        let place = Self { at, ..self };
        let mut cells = Vec::new();
        for (y, row) in rows.into_iter().enumerate() {
            for cell in row {
                let body = place.element(cell);
                // Typst would otherwise fill a row that has fewer cells with those of the next one
                let cell = TableCell::new(body).with_y(Custom(y)).with_colspan(column_span(cell));

                cells.push(TableChild::Item(TableItem::Cell(Packed::new(cell))));
            }
        }

        TableElem::new(cells)
            .with_columns(auto_columns(columns))
            .with_stroke(Celled::Value(Sides::splat(Some(None))))
            .with_inset(Celled::Value(inset(INSET, 2.5)))
            .pack()
    }

    /// Any whitespace is a space, as in HTML.
    fn words(self, text: &str) -> Content {
        let words: Vec<&str> = text.split(is_space).filter(|word| !word.is_empty()).collect();
        if words.is_empty() {
            return space(!text.is_empty());
        }

        Content::sequence([
            space(text.starts_with(is_space)),
            self.text(&words.join(" ")),
            space(text.ends_with(is_space)),
        ])
    }
}

/// PDF/UA allows only one line in a text, and the one through it says more than the one below it.
fn underlined(body: Content, is_struck: bool) -> Content {
    if is_struck || has_line_through(&body) {
        body
    } else {
        body.underlined()
    }
}

/// The app's texts can link to its own pages, which a PDF cannot.
fn link(address: &str, body: Content, is_struck: bool, at: Context) -> Content {
    let address = address.trim_ascii();
    let is_external = ["http:", "https:", "mailto:", "tel:"]
        .iter()
        .any(|kind| address.starts_with(kind));
    let Some(address) = Url::new(encoded(address)).ok().filter(|_| is_external) else {
        return body;
    };
    let body = underlined(body, is_struck).colored(at.link_color);
    if at.is_in_header_row() {
        // PDF/UA allows no links in headings, since they are repeated on the next pages
        return body;
    }

    LinkElem::new(LinkTarget::Dest(Destination::Url(address)), body).pack()
}

/// A text that is nothing but a link.
pub fn text_with_link(source: &str, address: &str, at: Context) -> Content {
    link(address, rich_text(source, Flow::Inline, at), false, at)
}

fn space(is_there: bool) -> Content {
    if is_there {
        SpaceElem::shared().clone()
    } else {
        Content::empty()
    }
}

/// Text that is right below the text before it, as if it was in the same paragraph.
fn line(body: Content) -> Content {
    block(body)
        .with_above(parts_spacing(LEADING))
        .with_below(parts_spacing(LEADING))
        .pack()
}

/// Text on lines of its own that start further in.
fn indented(body: Content, indent: f64) -> Content {
    let left = Some(points(indent).into());

    line(
        block(body)
            .with_inset(Sides {
                left,
                ..Sides::default()
            })
            .pack(),
    )
}

/// The size of raised and lowered text, which apps also use for whole sentences in small print.
fn small_print() -> TextSize {
    TextSize(parts_of_the_size(0.83))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn parsed(source: &str) -> String {
        RichText::parse(source).0.root_element().inner_html()
    }

    #[test]
    fn markdown_and_html_become_the_same_kind_of_elements() {
        assert_eq!(
            parsed("**a** <strong>b</strong>"),
            "<p><strong>a</strong> <strong>b</strong></p>"
        );
    }

    #[test]
    fn tables_strikethrough_and_addresses_are_markdown_too() {
        assert_eq!(
            parsed("~~a~~ www.altinn.no"),
            r#"<p><del>a</del> <a href="http://www.altinn.no">www.altinn.no</a></p>"#
        );
        assert!(parsed("|a|\n|-|\n|b|").contains("<td>b</td>"));
    }

    #[test]
    fn html_that_is_not_closed_still_has_its_content() {
        assert_eq!(parsed("<div><b>a"), "<div><b>a</b></div>");
    }

    #[test]
    fn numbers_are_read_as_in_html() {
        let numbers = [" 7", "+7", "7. ", "7,5", "2147483647", "2147483648", "x7", ""];

        assert_eq!(
            numbers.map(whole_number),
            [Some(7), Some(7), Some(7), Some(7), Some(2147483647), None, None, None]
        );
    }

    #[test]
    fn escaped_text_is_text() {
        assert_eq!(parsed("&lt;b&gt; 1\\. a"), "<p>&lt;b&gt; 1. a</p>");
    }
}
