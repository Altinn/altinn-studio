//! The app's texts, which are Markdown with HTML in it.

use std::ops::ControlFlow;

use comrak::Options;
use ego_tree::{NodeRef, iter::Edge};
use scraper::{ElementRef, Html, Node};
use typst::{
    foundations::{Content, NativeElement, Smart::Custom},
    layout::{Alignment, Sides},
    model::{Destination, LinkElem, LinkTarget, ParElem, QuoteElem, Url},
    text::{LinebreakElem, SpaceElem, StrikeElem, SubElem, SuperElem, TextSize},
};

use crate::{
    blocks::{HeadingLook, heading},
    context::Context,
    elements::{Styled, block, divider, paragraphs, parts_spacing, wide_block},
    look::{LEADING, LINE, Line, TEXT_SIZE, heading_size, parts_of_the_size, points},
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

fn is_paragraph(element: ElementRef<'_>) -> bool {
    name(element) == "p"
}

/// The level of a heading.
fn heading_level(element: ElementRef<'_>) -> Option<usize> {
    let index = HEADINGS.iter().position(|tag| *tag == name(element))?;

    Some(index + 1)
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
        Content::sequence(parent.children().map(|node| self.node(node)).collect::<Vec<_>>())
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

        let tag = name(element);
        match tag {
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
    fn escaped_text_is_text() {
        assert_eq!(parsed("&lt;b&gt; 1\\. a"), "<p>&lt;b&gt; 1. a</p>");
    }
}
