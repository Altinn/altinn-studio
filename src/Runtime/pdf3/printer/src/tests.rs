//! What documents look like when they are printed, and what is in the structure for screen readers.

use serde_json::{Value, json};
use typst::{
    foundations::{Bytes, NativeElement},
    introspection::Introspector,
    layout::{Frame, FrameItem},
    model::ParElem,
    text::{Font, TextItem},
};

use typst_layout::PagedDocument;

use super::*;
use crate::pdf::lay_out;

/// The fonts that Typst itself comes with, and the first of them once more in the medium weight that they lack.
pub fn fonts() -> Fonts {
    let files = typst_assets::fonts().map(Bytes::new);

    Fonts::new(files.chain([medium_font()]).flat_map(Font::iter).collect())
}

fn medium_font() -> Bytes {
    let mut file = typst_assets::fonts().next().unwrap().to_vec();
    let entry = file.windows(4).position(|name| name == b"OS/2").unwrap();
    let table = u32::from_be_bytes(file[entry + 8..entry + 12].try_into().unwrap()) as usize;
    file[table + 4..table + 6].copy_from_slice(&500_u16.to_be_bytes());

    Bytes::new(file)
}

fn document_with(blocks: Value) -> Vec<u8> {
    json!({ "language": "nb", "name": "Test", "heading": "Test", "blocks": blocks })
        .to_string()
        .into_bytes()
}

fn compiled(blocks: Value) -> PagedDocument {
    laid_out(&document_with(blocks))
}

fn laid_out(document: &[u8]) -> PagedDocument {
    let fonts = fonts();
    let document = serde_json::from_slice(document).unwrap();

    lay_out(&page::document(&document, &fonts).unwrap(), &fonts).unwrap()
}

/// Something on a page: its text, or "image", with its edges and how its text looks.
#[derive(Debug)]
struct Printed {
    content: String,
    left: f64,
    top: f64,
    bottom: f64,
}

fn printed(blocks: Value) -> Vec<Printed> {
    printed_pages(blocks).remove(0)
}

fn printed_pages(blocks: Value) -> Vec<Vec<Printed>> {
    let document = compiled(blocks);

    document.pages().iter().map(|page| items_in(&page.frame)).collect()
}

fn items_in(frame: &Frame) -> Vec<Printed> {
    let mut items = Vec::new();
    collect(frame, (0.0, 0.0), &mut items);

    items
}

/// What a PDF says that the glyphs are, which is what readers search and copy.
fn read(text: &TextItem) -> String {
    let mut ranges: Vec<_> = text.glyphs.iter().map(|glyph| glyph.range()).collect();
    ranges.sort_by_key(|range| range.start);
    ranges.dedup();

    ranges.into_iter().map(|range| &text.text[range]).collect()
}

fn collect(frame: &Frame, offset: (f64, f64), items: &mut Vec<Printed>) {
    for (position, item) in frame.items() {
        let x = offset.0 + position.x.to_pt();
        let y = offset.1 + position.y.to_pt();
        match item {
            FrameItem::Group(group) => collect(&group.frame, (x, y), items),
            FrameItem::Text(text) => items.push(Printed {
                content: read(text),
                left: x,
                top: y - text.size.to_pt(),
                bottom: y,
            }),
            FrameItem::Image(_, size, _) => items.push(Printed {
                content: "image".into(),
                left: x,
                top: y,
                bottom: y + size.y.to_pt(),
            }),
            _ => {}
        }
    }
}

fn find<'a>(items: &'a [Printed], content: &str) -> &'a Printed {
    items.iter().find(|item| item.content.starts_with(content)).unwrap()
}

/// A field with only an answer.
fn answered(answer: Value) -> Value {
    json!({ "type": "field", "answer": answer })
}

fn field(value: &str) -> Value {
    answered(json!({ "type": "value", "content": value }))
}

#[test]
fn the_lines_of_a_long_answer_are_equally_far_apart() {
    // Empty where a paragraph could start or end
    let is_empty = |number: usize| [99, 100, 101, 200, 201, 300].contains(&number);
    let line = |number: usize| {
        if is_empty(number) {
            String::new()
        } else {
            format!("Linje {number}")
        }
    };
    let lines: Vec<String> = (0..400).map(line).collect();

    let pages = printed_pages(json!([field(&lines.join("\n"))]));

    let mut distances = Vec::new();
    for page in pages {
        let number = |item: &Printed| item.content.strip_prefix("Linje ")?.parse::<usize>().ok();
        let lines: Vec<(usize, f64)> = page.iter().filter_map(|item| Some((number(item)?, item.top))).collect();
        distances.extend(
            lines
                .windows(2)
                .map(|pair| (pair[1].1 - pair[0].1) / (pair[1].0 - pair[0].0) as f64),
        );
    }
    assert!(distances.len() > 350);
    assert!(
        distances.iter().all(|distance| (distance - distances[0]).abs() < 0.01),
        "{distances:?}"
    );
}

#[test]
fn a_long_answer_is_divided_into_paragraphs() {
    let paragraphs = |lines: usize| {
        let answer = vec!["Linje"; lines].join("\n");

        compiled(json!([field(&answer)]))
            .introspector()
            .query(&ParElem::ELEM.select())
            .len()
    };

    assert_eq!([100, 250].map(paragraphs), [1, 3]);
}

#[test]
fn columns_are_in_the_same_places_in_every_line() {
    let days = ["ma", "ti", "on", "to", "fr", "lø", "sø"].map(|day| {
        let mut field = field(day);
        field["width"] = if day == "fr" { 4 } else { 2 }.into();
        field
    });
    let items = printed(days.to_vec().into());

    assert!(find(&items, "lø").top > find(&items, "ma").bottom);
    assert_eq!(find(&items, "lø").left, find(&items, "ma").left);
    assert_eq!(find(&items, "sø").left, find(&items, "ti").left);
}

#[test]
fn a_document_that_is_not_json_is_an_error() {
    assert!(print(&Fonts::new(Vec::new()), b"ikke json").is_err());
}
