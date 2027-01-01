//! What documents look like when they are printed, and what is in the structure for screen readers.

use std::fs;

use base64::{Engine, prelude::BASE64_STANDARD};
use serde_json::{Value, json};
use typst::{
    foundations::{Bytes, Content, NativeElement, StyleChain},
    introspection::{Introspector, Location, Tag},
    layout::{Frame, FrameItem},
    model::{Destination, HeadingElem, ParElem, TableCell},
    pdf::ArtifactElem,
    text::{Font, FontWeight, TextItem},
    visualize::ImageElem,
};

use typst_layout::PagedDocument;

use super::*;
use crate::{images::tests::PHOTO_FOR_PRINTING_INK, look::GAP_WITHIN, pdf::lay_out};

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

/// Shows a text in some kind of block.
type Show<'a> = &'a dyn Fn(&str) -> Value;

fn document_with(blocks: Value) -> Vec<u8> {
    json!({ "language": "nb", "name": "Test", "heading": "Test", "blocks": blocks })
        .to_string()
        .into_bytes()
}

fn print_blocks(blocks: Value) -> Result<Vec<u8>, Unprintable> {
    print(&fonts(), &document_with(blocks))
}

fn compiled(blocks: Value) -> PagedDocument {
    laid_out(&document_with(blocks))
}

fn laid_out(document: &[u8]) -> PagedDocument {
    let fonts = fonts();
    let document = serde_json::from_slice(document).unwrap();

    lay_out(&page::document(&document, &fonts).unwrap(), &fonts).unwrap()
}

/// How wide the only image in the document is, in the pixels that browsers print 96 of to the inch.
fn printed_image_width(mut properties: Value) -> f64 {
    properties["type"] = "image".into();
    properties["align"] = "start".into();

    let widths: Vec<f64> = compiled(json!([properties]))
        .pages()
        .iter()
        .flat_map(|page| image_widths(&page.frame))
        .collect();

    assert_eq!(widths.len(), 1);
    (widths[0] / 0.75).round()
}

fn image_widths(frame: &Frame) -> Vec<f64> {
    frame
        .items()
        .flat_map(|(_, item)| match item {
            FrameItem::Group(group) => image_widths(&group.frame),
            FrameItem::Image(_, size, _) => vec![size.x.to_pt()],
            _ => Vec::new(),
        })
        .collect()
}

/// The colors of the areas on the first page.
fn fills(blocks: Value) -> Vec<String> {
    fn fills_in(frame: &Frame) -> Vec<String> {
        frame
            .items()
            .flat_map(|(_, item)| match item {
                FrameItem::Group(group) => fills_in(&group.frame),
                FrameItem::Shape(shape, _) => shape.fill.iter().map(|fill| format!("{fill:?}")).collect(),
                _ => Vec::new(),
            })
            .collect()
    }

    fills_in(&compiled(blocks).pages()[0].frame)
}

/// Something on a page: its text, or "image", with its edges and how its text looks.
#[derive(Debug)]
struct Printed {
    content: String,
    left: f64,
    right: f64,
    top: f64,
    bottom: f64,
    size: f64,
    weight: Option<FontWeight>,
    color: String,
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

/// How thick the dashed lines are.
fn dashed_lines(frame: &Frame) -> Vec<f64> {
    frame
        .items()
        .flat_map(|(_, item)| match item {
            FrameItem::Group(group) => dashed_lines(&group.frame),
            FrameItem::Shape(shape, _) => {
                let dashed = shape.stroke.iter().filter(|stroke| stroke.dash.is_some());

                dashed.map(|stroke| stroke.thickness.to_pt()).collect()
            }
            _ => Vec::new(),
        })
        .collect()
}

fn printed_with_footer(footer: Value) -> Vec<Printed> {
    let document = json!({ "language": "nb", "name": "Test", "footer": footer, "blocks": [text("Tekst")] });
    let printed = laid_out(document.to_string().as_bytes());

    items_in(&printed.pages()[0].frame)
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
                right: x + text.width().to_pt(),
                top: y - text.size.to_pt(),
                bottom: y,
                size: text.size.to_pt(),
                weight: Some(text.font.info().variant.weight),
                color: format!("{:?}", text.fill),
            }),
            FrameItem::Image(_, size, _) => items.push(Printed {
                content: "image".into(),
                left: x,
                right: x + size.x.to_pt(),
                top: y,
                bottom: y + size.y.to_pt(),
                size: 0.0,
                weight: None,
                color: String::new(),
            }),
            _ => {}
        }
    }
}

fn count_links(blocks: Value) -> usize {
    link_addresses(blocks).len()
}

fn link_addresses(blocks: Value) -> Vec<String> {
    fn find_in(frame: &Frame) -> Vec<String> {
        let find = |item: &FrameItem| match item {
            FrameItem::Group(group) => find_in(&group.frame),
            FrameItem::Link(Destination::Url(address), _) => vec![address.as_str().to_owned()],
            _ => Vec::new(),
        };

        frame.items().flat_map(|(_, item)| find(item)).collect()
    }

    find_in(&compiled(blocks).pages()[0].frame)
}

/// The headings, paragraphs, table cells and images that have a text in the document, as the tags of Typst's elements say. The
/// PDF gets its structure from the same tags. A text that is in no such element has a "-" in front.
fn structure(blocks: Value) -> Vec<String> {
    fn describe(element: &Content) -> Option<(String, String)> {
        let styles = StyleChain::default();
        if let Some(image) = element.to_packed::<ImageElem>() {
            let alt = image.alt.get_cloned(styles).unwrap_or_default();

            return Some(("Figure".into(), alt.to_string()));
        }
        let name = if let Some(heading) = element.to_packed::<HeadingElem>() {
            format!("H{}", heading.resolve_level(styles))
        } else if element.is::<TableCell>() {
            "Cell".into()
        } else if element.is::<ParElem>() {
            "P".into()
        } else {
            return None;
        };

        Some((name, String::new()))
    }

    /// The elements that the current place is in are open, each with the number of its part.
    fn read(
        frame: &Frame,
        open: &mut Vec<(Location, usize)>,
        skipped: &mut Vec<Location>,
        parts: &mut Vec<(String, String)>,
    ) {
        for (_, item) in frame.items() {
            match item {
                FrameItem::Group(group) => read(&group.frame, open, skipped, parts),
                FrameItem::Tag(Tag::Start(element, _)) => {
                    let location = element.location().unwrap();
                    if element.is::<ArtifactElem>() {
                        skipped.push(location);
                    } else if skipped.is_empty()
                        && let Some(part) = describe(element)
                    {
                        open.push((location, parts.len()));
                        parts.push(part);
                    }
                }
                FrameItem::Tag(Tag::End(location, ..)) => {
                    open.retain(|(opened, _)| opened != location);
                    skipped.retain(|opened| opened != location);
                }
                FrameItem::Text(text) if skipped.is_empty() => match open.last() {
                    Some((_, part)) => parts[*part].1.push_str(&text.text),
                    None => parts.push(("-".into(), text.text.to_string())),
                },
                _ => {}
            }
        }
    }

    let (mut open, mut skipped, mut parts) = (Vec::new(), Vec::new(), Vec::new());
    for page in compiled(blocks).pages() {
        read(&page.frame, &mut open, &mut skipped, &mut parts);
    }
    // A cell has no text of its own when there are paragraphs in it
    let parts = parts.into_iter().filter(|(_, text)| !text.is_empty());

    // The first one is the document's own heading
    parts.skip(1).map(|(name, text)| format!("{name} {text}")).collect()
}

fn find<'a>(items: &'a [Printed], content: &str) -> &'a Printed {
    items.iter().find(|item| item.content.starts_with(content)).unwrap()
}

fn space_between(items: &[Printed], upper: &str, lower: &str) -> f64 {
    find(items, lower).top - find(items, upper).bottom
}

fn widest_line(blocks: Value) -> f64 {
    printed(blocks)
        .iter()
        .map(|item| item.right - item.left)
        .fold(0.0, f64::max)
}

/// How far to the right anything on any of the pages is.
fn right_edge(blocks: Value) -> f64 {
    let pages = printed_pages(blocks);

    pages.iter().flatten().map(|item| item.right).fold(0.0, f64::max)
}

/// Where a block with a width in the layout ends, from the edge of the paper.
fn column_edge(width: usize) -> f64 {
    54.0 + (487.3 + 12.0) / 12.0 * width as f64 - 12.0
}

fn in_column(width: usize, mut block: Value) -> Value {
    block["width"] = width.into();
    block
}

/// It is as wide in all weights.
const LETTER: &str = "\u{2588}";

fn text(content: &str) -> Value {
    json!({ "type": "text", "content": content })
}

fn cell(blocks: Value) -> Value {
    json!({ "blocks": blocks })
}

fn row(is_header: bool, cells: Value) -> Value {
    json!({ "isHeader": is_header, "cells": cells })
}

/// A field with only an answer.
fn answered(answer: Value) -> Value {
    json!({ "type": "field", "answer": answer })
}

fn field(value: &str) -> Value {
    answered(json!({ "type": "value", "content": value }))
}

fn list(items: &[&str]) -> Value {
    answered(json!({ "type": "list", "items": items }))
}

/// Everything that the user could choose.
fn choices(items: Value, is_single: bool, is_row: bool) -> Value {
    answered(json!({ "type": "choices", "items": items, "isSingle": is_single, "isRow": is_row }))
}

fn notice(kind: &str) -> Value {
    json!({ "type": "notice", "kind": kind, "severity": "info", "content": "Obs" })
}

fn table(kind: &str, title: &str) -> Value {
    let rows = json!([row(true, json!([cell(json!([text("Celle")]))]))]);

    json!({
        "type": "table", "kind": kind, "title": title, "description": "Beskrivelse", "rows": rows,
    })
}

fn table_with_one_cell(is_header: bool, blocks: Value) -> Value {
    let rows = json!([row(is_header, json!([cell(blocks)]))]);

    json!({ "type": "table", "kind": "standard", "rows": rows })
}

fn table_of(kind: &str, rows: Vec<Value>) -> Value {
    json!({ "type": "table", "kind": kind, "rows": rows })
}

fn one_cell_row(content: &str) -> Value {
    row(false, json!([cell(json!([text(content)]))]))
}

fn image_of_width(pixels: u32) -> String {
    let image = format!(r#"<svg xmlns="http://www.w3.org/2000/svg" width="{pixels}" height="9"/>"#);

    BASE64_STANDARD.encode(image)
}

fn group(frame: &str, title: &str, blocks: Value) -> Value {
    json!({
        "type": "group", "kind": frame, "title": title, "titleLevel": 2, "blocks": blocks,
    })
}

/// Text that takes about so many parts of a page.
fn text_of_height(part: f64) -> Value {
    text(&vec!["Fyll"; (part * 60.0) as usize].join("<br>"))
}

/// The numbers of the pages that a text is on.
fn pages_with(pages: &[Vec<Printed>], content: &str) -> Vec<usize> {
    let is_on = |page: &Vec<Printed>| page.iter().any(|item| item.content.starts_with(content));

    (1..)
        .zip(pages)
        .filter(|(_, page)| is_on(page))
        .map(|(number, _)| number)
        .collect()
}

fn assert_is_pdf(result: Result<Vec<u8>, Unprintable>) {
    let pdf = result.unwrap();
    assert!(pdf.starts_with(b"%PDF"));
}

#[test]
fn a_document_with_every_kind_of_block_can_be_printed() {
    assert_is_pdf(print(&fonts(), include_bytes!("../training/every-block.json")));
}

#[test]
fn what_released_app_libraries_send_can_be_printed() {
    let folder = concat!(env!("CARGO_MANIFEST_DIR"), "/tests/documents");
    let mut files = 0;
    for file in fs::read_dir(folder).unwrap() {
        let path = file.unwrap().path();
        let examples = fs::read_to_string(&path).unwrap();
        // The app's test writes a byte order mark first
        let documents: Vec<Value> = serde_json::from_str(examples.trim_start_matches('\u{feff}')).unwrap();
        for (index, document) in documents.iter().enumerate() {
            let (text, place) = (document.to_string(), format!("document {index} in {}", path.display()));
            // What the printer itself says about a field does not name it
            if let Err(error) = serde_json::from_str::<Document>(&text) {
                panic!("{place}: {error}");
            }
            let result = print(&fonts(), text.as_bytes());
            assert!(result.is_ok(), "{place}: {result:?}");
        }
        files += 1;
    }

    assert_ne!(files, 0);
}

#[test]
fn headings_that_skip_levels_or_are_empty_do_not_stop_the_pdf() {
    assert_is_pdf(print_blocks(json!([
        json!({ "type": "text", "content": "#### Dypt\n\n# Grunt\n\n### Midt i" }),
        json!({ "type": "heading", "level": 4, "content": "" }),
        json!({ "type": "group", "kind": "plain", "title": "+", "titleLevel": 2, "blocks": [] }),
        json!({ "type": "group", "kind": "plain", "title": "### Tittel", "titleLevel": 4, "blocks": [] }),
    ])));
}

#[test]
fn a_heading_in_a_heading_is_a_part_of_it() {
    for source in [
        "Over\n\n<h4><div>Vedlegg<h2>Tegninger</h2></div></h4>",
        "<h1>Over<div><h4>Vedlegg</h4></div></h1><h3>Tegninger</h3>",
    ] {
        assert_is_pdf(print_blocks(json!([text(source)])));
    }

    let items = printed(json!([text("Over\n\n<h4><div>Vedlegg<h2>Tegninger</h2></div></h4>")]));
    assert_eq!(items.last().unwrap().content, "Vedlegg Tegninger");
}

#[test]
fn parts_of_a_title_are_apart_from_each_other_and_not_from_what_is_after_the_title() {
    let label = "<div>En</div><p>to</p><table><tr><td>tre</td><td>fire</td></tr></table><h2>fem</h2>";
    let mut answer = field("Ja");
    answer["label"] = label.into();
    answer["labelPlacement"] = "sameLine".into();
    let items = printed(json!([answer]));

    assert_eq!(
        items[1..].iter().map(|item| item.content.as_str()).collect::<String>(),
        "En to tre fire fem: Ja"
    );
}

#[test]
fn elements_in_each_other_do_not_stop_the_pdf_however_many_they_are() {
    for start in [
        ">",
        "<ul><li>",
        "<ul>Inne",
        "<ul>Inne<li>",
        "<blockquote><li>",
        "<div>",
        "<b>",
        "<table><tr><td>",
        "<table><caption><div>",
    ] {
        for count in [30, 1000] {
            let source = format!("Over\n\n{} Innerst", start.repeat(count));

            assert_is_pdf(print_blocks(json!([
                text(&source),
                group("accordion", "Tittel", json!([text(&source)]))
            ])));
        }
    }
}

#[test]
fn what_is_too_deep_in_a_text_keeps_its_words() {
    let inner = "En<span> </span>to <ul><li>tre</li><li>fire</li></ul>\
        <style>p {}</style><template><p>nei</p></template><title>nei</title><p>fem<i>seks</i>sju</p>";
    let words = |levels: usize| {
        let items = printed(json!([text(&format!("{}{inner}", "<div>".repeat(levels)))]));

        items[1..]
            .iter()
            .map(|item| item.content.clone())
            .collect::<Vec<_>>()
            .join("|")
    };

    // The elements in the last one that is formatted are separate from each other too
    assert_eq!(words(8), "En to tre fire fem seks sju");
    assert_eq!(words(9), "En to tre fire fem seks sju");
}

#[test]
fn a_text_with_a_line_through_it_and_one_below_it_has_only_the_first() {
    for source in [
        "~~[Lenke](https://altinn.no)~~",
        "[~~Lenke~~](https://altinn.no)",
        "<u>a <s>b</s></u>",
        "<del><b><ins>a</ins></b></del>",
    ] {
        assert_is_pdf(print_blocks(json!([text(source)])));
    }

    let lines = |source: &str| heights_of_lines(&compiled(json!([text(source)])).pages()[0].frame, 0.0);
    // How far below the line that the text stands on
    let line = |source: &str| {
        let bottom = printed(json!([text(source)])).last().unwrap().bottom;
        let lines = lines(source);

        assert_eq!(lines.len(), 1, "{source}");
        lines[0] - bottom
    };
    assert!(line("<u>a</u>") > 0.0);
    assert!(line("<s>a</s>") < 0.0);
    assert!(line("<u><s>a</s></u>") < 0.0 && line("<s><u>a</u></s>") < 0.0);
    assert_eq!(lines("<s>a</s> <u>b</u>").len(), 2);
}

fn heights_of_lines(frame: &Frame, top: f64) -> Vec<f64> {
    let lines = frame.items().flat_map(|(position, item)| {
        let y = top + position.y.to_pt();
        match item {
            FrameItem::Group(group) => heights_of_lines(&group.frame, y),
            FrameItem::Shape(..) => vec![y],
            _ => Vec::new(),
        }
    });

    lines.collect()
}

#[test]
fn characters_without_a_font_do_not_stop_the_pdf() {
    assert_is_pdf(print_blocks(json!([
        json!({ "type": "text", "content": "\u{f0b7} \u{10ffff} \u{feff}\u{0} \u{4e2d}\u{301}" }),
    ])));
}

#[test]
fn an_accent_that_only_a_later_font_has_does_not_stop_the_pdf() {
    let accents = ('\u{300}'..='\u{36f}').chain('\u{20d0}'..='\u{20f0}');
    let text: Vec<String> = accents.map(|accent| format!("]{accent}")).collect();

    assert_is_pdf(print_blocks(json!([
        json!({ "type": "text", "content": text.join(" ") }),
    ])));
}

#[test]
fn a_photo_for_printing_ink_and_a_drawing_with_a_long_comment_are_printed() {
    let drawing = |before: &str| {
        format!(r#"{before}<svg xmlns="http://www.w3.org/2000/svg" width="90" height="90"/>"#).into_bytes()
    };
    let comment = format!("<!-- {} -->", "lisens ".repeat(400));

    for image in [PHOTO_FOR_PRINTING_INK.to_vec(), drawing(&comment)] {
        let data = BASE64_STANDARD.encode(image);
        let block = json!({ "type": "image", "data": data, "alt": "Et bilde" });

        assert!(
            printed(json!([block])).iter().any(|item| item.content == "image"),
            "{data}"
        );
        assert_is_pdf(print_blocks(json!([block])));
    }
}

#[test]
fn an_image_with_an_empty_text_about_it_does_not_stop_the_pdf() {
    assert_is_pdf(print_blocks(json!([
        json!({ "type": "image", "data": image_of_width(9), "alt": "" })
    ])));
}

#[test]
fn a_picture_that_cannot_be_printed_stops_the_pdf_wherever_it_is() {
    let print_all = |logo: &str, image: &str, tile: &str| {
        let image = json!({ "type": "image", "data": image });
        let tile = json!({ "data": tile, "x": 0, "y": 0 });
        let map = answered(json!({ "type": "map", "width": 650, "height": 300, "tiles": [tile], "attribution": "" }));
        let mut document: Value = serde_json::from_slice(&document_with(json!([image, map]))).unwrap();
        document["logo"] = json!({ "data": logo, "size": "small" });

        print(&fonts(), document.to_string().as_bytes())
    };
    let good = &image_of_width(9);
    let damaged = &BASE64_STANDARD.encode("ikke et bilde");
    let unsupported = &BASE64_STANDARD.encode("BM bilde");
    let for_now = |name: &str| Err(Unprintable::ForNow(format!("{name} is damaged")));
    let for_good = |name: &str| {
        let reason = format!("{name} cannot be in a PDF, since it is image/bmp");

        Err(Unprintable::ForGood(reason))
    };

    assert_is_pdf(print_all(good, good, good));
    assert_eq!(print_all(damaged, good, good), for_now("The logo"));
    assert_eq!(print_all(good, damaged, good), for_now("An image"));
    assert_eq!(print_all(good, good, damaged), for_now("A piece of a map"));
    assert_eq!(print_all(unsupported, good, good), for_good("The logo"));
    assert_eq!(print_all(good, unsupported, good), for_good("An image"));
    assert_eq!(print_all(good, good, unsupported), for_good("A piece of a map"));
    // The document can never be printed, also when the damaged picture is whole
    assert_eq!(print_all(damaged, unsupported, good), for_good("An image"));
    assert_eq!(print_all(unsupported, damaged, good), for_good("The logo"));
}

#[test]
fn an_image_is_sized_from_its_own_width() {
    assert_eq!(
        printed_image_width(json!({ "data": image_of_width(120), "scale": 0.5 })),
        60.0
    );
    assert_eq!(
        printed_image_width(json!({ "data": image_of_width(120), "scale": 4 })),
        480.0
    );
}

#[test]
fn an_image_wider_than_the_page_is_sized_from_the_page() {
    let page = printed_image_width(json!({ "data": image_of_width(2000), "scale": 1 }));

    assert_eq!(page, 650.0);
    assert_eq!(
        printed_image_width(json!({ "data": image_of_width(2000), "scale": 0.5 })),
        325.0
    );
}

#[test]
fn an_image_is_not_wider_than_its_maximum() {
    assert_eq!(
        printed_image_width(json!({ "data": image_of_width(300), "maxWidth": 150 })),
        150.0
    );
    assert_eq!(
        printed_image_width(json!({ "data": image_of_width(120), "maxWidth": 150 })),
        120.0
    );
}

#[test]
fn a_picture_that_the_user_has_uploaded_is_at_most_150_pixels_wide() {
    let width = |pixels: u32| {
        let picture = answered(json!({ "type": "picture", "data": image_of_width(pixels) }));

        (image_widths(&compiled(json!([picture])).pages()[0].frame)[0] / 0.75).round()
    };

    assert_eq!([300, 120].map(width), [150.0, 120.0]);
}

#[test]
fn a_label_is_closest_to_what_it_is_for() {
    let tile = json!({ "data": image_of_width(256) });
    let labeled = [
        (list(&["Svar"]), "Svar"),
        (
            answered(json!({ "type": "picture", "data": image_of_width(90) })),
            "image",
        ),
        (
            answered(json!({ "type": "map", "width": 650, "height": 300, "tiles": [tile], "attribution": "" })),
            "image",
        ),
    ];

    for (mut labeled, content) in labeled {
        labeled["label"] = "Navn".into();
        let items = printed(json!([text("Over"), labeled]));

        assert!(
            space_between(&items, "Navn", content) < space_between(&items, "Over", "Navn"),
            "{items:?}"
        );
    }
}

#[test]
fn a_description_is_closer_to_its_title_than_to_the_content() {
    for kind in ["standard", "grid", "subform", "files"] {
        let items = printed(json!([table(kind, "Tittel")]));

        assert!(
            space_between(&items, "Tittel", "Beskrivelse") < space_between(&items, "Beskrivelse", "Celle"),
            "{kind}: {items:?}"
        );
    }
}

#[test]
fn a_title_in_any_frame_is_above_the_content() {
    let frames = [
        "plain",
        "outlined",
        "panel",
        "indented",
        "box",
        "accordion",
        "accordions",
        "page",
        "aboutTheInstance",
    ];

    for frame in frames {
        let group = json!({
            "type": "group", "kind": frame, "title": "Tittel", "titleLevel": 2, "blocks": [text("Innhold")],
        });
        let items = printed(json!([group]));

        assert!(space_between(&items, "Tittel", "Innhold") > 0.0, "{frame}: {items:?}");
    }
}

#[test]
fn the_pages_of_a_form_follow_each_other_without_a_gap() {
    let page = |title: &str| group("page", title, json!([text("Innhold")]));
    let pages = printed(json!([page("Side"), page("Neste")]));
    let nested = printed(json!([page("Side"), text("Neste")]));

    assert!(space_between(&pages, "Innhold", "Neste") < space_between(&nested, "Innhold", "Neste"));
}

#[test]
fn the_title_of_what_is_known_about_the_instance_stands_out_more_than_other_titles() {
    let weight = |kind: &str| {
        let items = printed(json!([group(kind, "Tittel", json!([text("Innhold")]))]));

        find(&items, "Tittel").weight
    };

    assert!(weight("aboutTheInstance") > weight("plain"));
}

#[test]
fn a_title_is_as_large_as_the_headings_of_its_level_and_smaller_than_those_above() {
    let sizes = [2, 3, 4].map(|level| {
        let heading = json!({ "type": "heading", "level": level, "content": "Overskrift" });
        let group = json!({
            "type": "group", "kind": "plain", "title": "Tittel", "titleLevel": level, "blocks": [text("Innhold")],
        });
        let items = printed(json!([heading, group]));

        assert_eq!(find(&items, "Tittel").size, find(&items, "Overskrift").size);
        find(&items, "Tittel").size
    });

    assert!(sizes.is_sorted_by(|above, below| above > below), "{sizes:?}");
}

#[test]
fn a_label_is_above_before_or_beside_its_answer() {
    let place = |placement: Value| {
        let mut field = field("Svar");
        field["label"] = "Navn".into();
        field["labelPlacement"] = placement;
        let items = printed(json!([field]));
        let (label, answer) = (find(&items, "Navn"), find(&items, "Svar"));

        (label.bottom == answer.bottom, answer.left - label.left)
    };

    let (is_on_the_line, distance) = place(Value::Null);
    assert!(!is_on_the_line && distance == 0.0);
    let (is_on_the_line, distance) = place("sameLine".into());
    assert!(is_on_the_line && distance > 0.0 && distance < 50.0);
    let (is_on_the_line, distance) = place("beside".into());
    assert!(is_on_the_line && distance > 200.0);
}

#[test]
fn an_answer_without_a_label_is_at_the_start_of_the_line() {
    let mut beside = field("Svar");
    beside["labelPlacement"] = "beside".into();

    let left = |field: Value| find(&printed(json!([field])), "Svar").left;
    assert_eq!(left(beside), left(field("Svar")));
}

/// How a field looks in a group: its label's weight, its answer's weight, whether they are on the same line, and how many lines
/// there are below it.
fn look_in(kind: &str, field: Value) -> (FontWeight, FontWeight, bool, usize) {
    let blocks = json!([group(kind, "", json!([field]))]);
    let items = printed(blocks.clone());
    let (label, answer) = (find(&items, "Navn"), find(&items, "Svar"));
    let lines = dashed_lines(&compiled(blocks).pages()[0].frame).len();

    (
        label.weight.unwrap(),
        answer.weight.unwrap(),
        label.bottom == answer.bottom,
        lines,
    )
}

#[test]
fn a_field_looks_like_the_summary_that_it_is_in() {
    let field = |kind: &str| {
        let mut field = field("Svar");
        field["label"] = "Navn".into();
        field["kind"] = kind.into();
        field
    };
    let (regular, medium, semibold) = (FontWeight::REGULAR, FontWeight::MEDIUM, FontWeight::SEMIBOLD);

    for (group, kind, expected) in [
        ("plain", "asked", (regular, medium, false, 0)),
        ("plain", "given", (semibold, regular, false, 0)),
        ("plain", "upload", (semibold, regular, false, 0)),
        ("compactSummary", "asked", (regular, medium, true, 0)),
        ("compactSummary", "upload", (semibold, regular, false, 0)),
        ("box", "asked", (regular, medium, true, 0)),
        ("box", "upload", (regular, regular, true, 0)),
        ("oldSummary", "asked", (semibold, regular, false, 1)),
        ("oldSummaryWithoutLines", "asked", (semibold, regular, false, 0)),
    ] {
        assert_eq!(look_in(group, field(kind)), expected, "{kind} in {group}");
    }
    // The innermost of them counts, however deep the field is in it
    let deep = group("plain", "", json!([group("indented", "", json!([field("asked")]))]));
    assert_eq!(look_in("oldSummary", deep.clone()), (semibold, regular, false, 1));
    let inner = group("compactSummary", "", json!([deep]));
    assert_eq!(look_in("oldSummary", inner), (regular, medium, true, 0));
}

#[test]
fn an_answer_in_a_table_in_the_older_summary_has_no_line_of_its_own() {
    let table = table_of("standard", vec![row(false, json!([cell(json!([field("Svar")]))]))]);

    assert!(dashed_lines(&compiled(json!([group("oldSummary", "", json!([table]))])).pages()[0].frame).is_empty());
}

#[test]
fn the_label_of_a_map_stands_out_and_those_of_other_pictures_and_lists_do_not() {
    let label_weight = |answer: Value| {
        let mut field = answered(answer);
        field["label"] = "Navn".into();

        find(&printed(json!([field])), "Navn").weight.unwrap()
    };
    let map = json!({ "type": "map", "width": 2, "height": 1, "tiles": [], "attribution": "" });

    assert_eq!(label_weight(map), FontWeight::SEMIBOLD);
    for other in [
        json!({ "type": "picture", "data": image_of_width(9) }),
        json!({ "type": "list", "items": ["Svar"] }),
        json!({ "type": "choices", "items": [] }),
        json!({ "type": "transfer", "name": "a.pdf", "id": "1", "status": "Sendt", "severity": "success" }),
    ] {
        assert_eq!(label_weight(other), FontWeight::REGULAR);
    }
}

#[test]
fn only_the_last_answer_of_a_grid_in_the_older_summary_has_no_line_below_it() {
    let lines = |kind: &str| {
        let answers = group("gridAnswers", "", json!([field("En"), field("To"), field("Tre")]));

        dashed_lines(&compiled(json!([group(kind, "", json!([answers]))])).pages()[0].frame).len()
    };

    assert_eq!(["oldSummary", "oldSummaryWithoutLines"].map(lines), [2, 0]);
}

#[test]
fn several_texts_are_lines_in_the_older_summary_and_a_list_elsewhere() {
    let contents = |kind: &str| {
        let items = printed(json!([group(kind, "", json!([list(&["En", "To"])]))]));

        assert!(find(&items, "To").top > find(&items, "En").bottom);
        items[1..].iter().map(|item| item.content.clone()).collect::<Vec<_>>()
    };

    for kind in ["oldSummary", "oldSummaryWithoutLines"] {
        assert_eq!(contents(kind), ["En", "To"]);
    }
    assert_eq!(contents("compactSummary"), ["•", "En", "•", "To"]);
}

#[test]
fn lines_of_text_are_not_as_long_as_the_page_is_wide_but_answers_may_be() {
    let long = "ord ".repeat(60);

    assert!(widest_line(json!([text(&long)])) < 350.0);
    assert!(widest_line(json!([field(&long)])) > 450.0);
}

#[test]
fn a_notice_has_the_color_of_its_severity() {
    let color = |kind: &str, severity: &str| {
        let notice = json!({ "type": "notice", "kind": kind, "severity": severity, "content": "Obs" });

        fills(json!([notice]))
    };

    assert_eq!(color("panel", "error"), color("panel", "danger"));
    assert_ne!(color("panel", "error"), color("panel", "info"));
    assert_eq!(color("panel", "ukjent"), color("panel", "info"));
}

#[test]
fn a_file_of_any_kind_has_an_icon_and_its_name() {
    for name in ["kart.PDF", "regnskap.xlsx", "uten-endelse", ""] {
        let items = printed(json!([json!({ "type": "attachment", "name": name })]));

        assert!(items.iter().any(|item| item.content == "image"), "{name}: {items:?}");
        // An image that a screen reader would read has to say what it is of
        assert_is_pdf(print_blocks(json!([json!({ "type": "attachment", "name": name })])));
    }
}

#[test]
fn a_link_in_a_heading_that_is_repeated_on_the_next_page_does_not_stop_the_pdf() {
    let mut rows = vec![row(
        true,
        json!([cell(json!([text("[Veiledning](https://altinn.no)")]))]),
    )];
    rows.extend((0..100).map(|_| row(false, json!([cell(json!([text("[Lenke](https://altinn.no)")]))]))));

    assert_is_pdf(print_blocks(json!([
        json!({ "type": "table", "kind": "standard", "rows": rows })
    ])));
}

#[test]
fn a_link_in_a_table_works_unless_it_is_in_a_heading() {
    let links_in = |is_header: bool| {
        let table = table_with_one_cell(is_header, json!([text("[Lenke](https://altinn.no)")]));

        count_links(json!([table]))
    };

    assert_eq!((links_in(true), links_in(false)), (0, 1));
    let inner = table_with_one_cell(false, json!([text("[Lenke](https://altinn.no)")]));
    assert_eq!(count_links(json!([table_with_one_cell(true, json!([inner]))])), 0);
}

#[test]
fn text_in_a_group_in_a_table_has_the_size_of_the_other_text_in_the_table() {
    let group = json!({ "type": "group", "kind": "plain", "titleLevel": 4, "blocks": [text("Gruppe")] });
    let items = printed(json!([
        table_with_one_cell(false, json!([text("Celle"), group])),
        text("Utenfor")
    ]));

    assert_eq!(find(&items, "Gruppe").size, find(&items, "Celle").size);
    assert_ne!(find(&items, "Gruppe").size, find(&items, "Utenfor").size);
}

#[test]
fn a_table_heading_is_repeated_on_the_next_pages_only_when_it_is_first() {
    let times_printed = |rows_above: usize| {
        let mut rows = vec![one_cell_row("Rad"); 100];
        rows.insert(rows_above, row(true, json!([cell(json!([text("Overskrift")]))])));
        let pages = printed_pages(json!([table_of("standard", rows)]));

        pages
            .iter()
            .flatten()
            .filter(|item| item.content == "Overskrift")
            .count()
    };

    assert!(times_printed(0) > 1);
    assert_eq!(times_printed(10), 1);
}

#[test]
fn a_row_of_totals_at_the_top_of_a_table_is_not_repeated_with_the_heading_above_it() {
    let mut rows = vec![one_cell_row("Rad"); 100];
    rows.insert(0, row(true, json!([cell(json!([field("Sum")]))])));
    rows.insert(0, row(true, json!([cell(json!([text("Under")]))])));
    rows.insert(0, row(true, json!([cell(json!([text("Over")]))])));
    let pages = printed_pages(json!([table_of("grid", rows)]));

    let is_repeated = |content: &str| pages[1].iter().any(|item| item.content == content);
    assert_eq!(["Over", "Under", "Sum"].map(is_repeated), [true, true, false]);
}

#[test]
fn a_row_of_totals_has_a_heading_of_its_own_and_is_none_of_the_rows_below_it() {
    let text_cell = |content: &str| cell(json!([text(content)]));
    let row_of =
        |is_header: bool, name: &str, sum: &str| row(is_header, json!([text_cell(name), cell(json!([field(sum)]))]));
    let table = table_of(
        "grid",
        vec![
            row(true, json!([text_cell("Post"), text_cell("Beløp")])),
            row_of(false, "Lån", "10"),
            row_of(true, "Sum", "20"),
            row_of(false, "Gebyr", "30"),
        ],
    );
    let pdf = String::from_utf8_lossy(&print_blocks(json!([table])).unwrap()).into_owned();
    let part = |line: &str, start: &str, end: char| {
        let (_, rest) = line.split_once(start)?;

        rest.split_once(end).map(|(part, _)| part.to_owned())
    };
    let cells = pdf.lines().filter_map(|line| {
        let scope = part(line, "/Scope/", '/').unwrap_or("Data".into());

        Some((scope, part(line, "/Headers[", ']')?))
    });

    // The headings of each cell, by their columns and rows
    assert_eq!(
        cells.collect::<Vec<_>>(),
        [
            ("Column", ""),
            ("Column", ""),
            ("Data", "(U1x0y0)"),
            ("Data", "(U1x1y0)"),
            ("Row", "(U1x0y0)"),
            ("Data", "(U1x1y0)(U1x0y2)"),
            ("Data", "(U1x0y0)"),
            ("Data", "(U1x1y0)"),
        ]
        .map(|(scope, headings)| (scope.to_owned(), headings.to_owned()))
    );
}

#[test]
fn a_table_that_fits_on_one_page_is_not_split_and_takes_its_heading_along() {
    // About 35 rows fit on a page
    for (rows_above, rows, expected) in [
        (10, 15, [1, 1, 1]),
        (20, 15, [2, 2, 2]),
        (20, 40, [1, 1, 2]),
        // A heading would be alone on the page if the table left
        (0, 34, [1, 1, 2]),
    ] {
        let pages = printed_pages(json!([
            table_of("standard", vec![one_cell_row("Over"); rows_above]),
            json!({ "type": "heading", "level": 2, "content": "Overskrift" }),
            table_of(
                "standard",
                [vec![one_cell_row("Rad"); rows - 1], vec![one_cell_row("Siste")]].concat()
            ),
        ]));
        let page_of = |content: &str| {
            let is_on = |page: &Vec<Printed>| page.iter().any(|item| item.content == content);

            pages.iter().position(is_on).unwrap() + 1
        };

        assert_eq!(
            ["Overskrift", "Rad", "Siste"].map(page_of),
            expected,
            "{rows_above} + {rows}"
        );
    }
}

#[test]
fn a_line_is_not_mixed_with_the_one_that_ends_the_table_where_a_page_ends() {
    let mut rows = vec![one_cell_row("Rad"); 100];
    rows.push(row(true, json!([cell(json!([text("Sum")]))])));
    let document = compiled(json!([table_of("grid", rows)]));

    let dashed: Vec<f64> = document
        .pages()
        .iter()
        .flat_map(|page| dashed_lines(&page.frame))
        .collect();
    assert!(dashed.len() > 90);
    assert!(dashed.iter().all(|width| *width == dashed[0]), "{dashed:?}");
}

#[test]
fn answers_stand_out_in_a_row_of_totals_and_look_like_the_heading_in_a_heading() {
    let answer = |row: Value| {
        let items = printed(json!([json!({ "type": "table", "kind": "standard", "rows": [row] })]));

        (find(&items, "Svar").weight, find(&items, "Celle").weight)
    };
    let cells = json!([cell(json!([text("Celle")])), cell(json!([field("Svar")]))]);
    let mut totals = row(false, cells.clone());
    totals["isTotal"] = true.into();

    let (ordinary, text) = answer(row(false, cells.clone()));
    assert_eq!(ordinary, text);
    let (in_totals, text) = answer(totals);
    assert!(in_totals > text);
    let (in_heading, text) = answer(row(true, cells));
    assert_eq!(in_heading, text);
    assert!(in_heading > ordinary);
}

#[test]
fn a_cell_beside_a_taller_one_is_in_the_middle_except_in_the_rows_of_a_repeating_group() {
    let is_at_the_top = |kind: &str, is_header: bool| {
        let cells = json!([cell(json!([text("Over<br>Under")])), cell(json!([text("Celle")]))]);
        let items = printed(json!([
            json!({ "type": "table", "kind": kind, "rows": [row(is_header, cells)] })
        ]));

        find(&items, "Celle").top == find(&items, "Over").top
    };

    assert!(!is_at_the_top("grid", false));
    assert!(!is_at_the_top("repeatingGroup", true));
    assert!(is_at_the_top("repeatingGroup", false));
}

#[test]
fn the_text_of_an_alert_has_a_color_of_its_own_and_that_of_a_panel_does_not() {
    let color = |notice: Value| {
        let items = printed(json!([notice, text("Tekst")]));

        (find(&items, "Obs").color.clone(), find(&items, "Tekst").color.clone())
    };

    let (alert, other) = color(notice("alert"));
    assert_ne!(alert, other);
    let (panel, other) = color(notice("panel"));
    assert_eq!(panel, other);
}

#[test]
fn a_panel_has_a_smaller_icon_in_a_group_a_column_and_a_table() {
    let icon_size = |block: Value| {
        let items = printed(json!([block]));
        let icon = find(&items, "image");

        icon.bottom - icon.top
    };
    let panel_in = |kind: &str| icon_size(group(kind, "", json!([notice("panel")])));

    let ordinary = icon_size(notice("panel"));
    for kind in ["page", "openPage", "compactSummary", "oldSummary"] {
        assert_eq!(panel_in(kind), ordinary, "{kind}");
    }
    for kind in ["plain", "outlined", "box", "accordion"] {
        assert!(panel_in(kind) < ordinary, "{kind}");
    }
    for width in [6, 12] {
        assert!(icon_size(in_column(width, notice("panel"))) < ordinary, "{width}");
    }
    assert!(icon_size(table_with_one_cell(false, json!([notice("panel")]))) < ordinary);
    let page = group("openPage", "", json!([notice("panel")]));
    assert_eq!(icon_size(group("indented", "", json!([page]))), ordinary);
}

#[test]
fn a_title_that_is_a_heading_in_markdown_has_no_spaces_around_it() {
    // Browsers read the wrong end tag as another heading, with nothing in it
    let group = group("plain", "<h3>Tittel<h3/>", json!([text("Innhold")]));

    let pdf = print_blocks(json!([group])).unwrap();
    // Where a reader sees them is in the bookmark
    assert!(String::from_utf8_lossy(&pdf).contains("/Title(Tittel)"));
}

#[test]
fn a_title_that_is_a_heading_in_markdown_looks_like_one_of_its_own_level() {
    for kind in ["standard", "grid", "subform"] {
        // Browsers read a wrong end tag as the start of another heading, with nothing in it
        for title in ["### Tittel", "<h3>Tittel<h3/>"] {
            let heading = json!({ "type": "heading", "level": 3, "content": "Overskrift" });
            let items = printed(json!([table(kind, title), heading]));
            let (title, heading) = (find(&items, "Tittel"), find(&items, "Overskrift"));

            assert_eq!((title.size, title.weight), (heading.size, heading.weight), "{kind}");
        }
    }
}

#[test]
fn a_link_is_as_large_as_answers_and_works_unless_it_is_to_the_app_itself() {
    let link = |address: &str| json!({ "type": "link", "content": "Lenke", "address": address });
    let items = printed(json!([link("https://altinn.no"), field("Svar")]));

    assert_eq!(find(&items, "Lenke").size, find(&items, "Svar").size);
    assert_eq!(count_links(json!([link("https://altinn.no")])), 1);
    assert_eq!(count_links(json!([link("/side")])), 0);
}

#[test]
fn an_address_has_only_the_characters_that_one_can_have_in_a_pdf() {
    let addresses = link_addresses(json!([
        json!({ "type": "link", "content": "Lenke", "address": "https://lovdata.no/lov/1998-07-17-56/§3-7" }),
        text("<a href='https://altinn.no/a b?c=%20&d=å'>Lenke</a>"),
        text("[Lenke](https://altinn.no/ø)"),
        json!({ "type": "link", "content": "Lenke", "address": " https://altinn.no/ " }),
        text("<a href='\n https://altinn.no/a '>Lenke</a>"),
    ]));

    assert_eq!(
        addresses,
        [
            "https://lovdata.no/lov/1998-07-17-56/%C2%A73-7",
            "https://altinn.no/a%20b?c=%20&d=%C3%A5",
            "https://altinn.no/%C3%B8",
            "https://altinn.no/",
            "https://altinn.no/a",
        ]
    );
}

#[test]
fn paragraphs_are_no_further_apart_than_lines() {
    let distance = |content: &str| {
        let items = printed(json!([text(content)]));

        space_between(&items, "Over", "Under")
    };

    assert_eq!(distance("Over\n\nUnder"), distance("Over<br>Under"));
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
fn a_text_of_one_paragraph_is_one_with_its_formatting_in_it() {
    let sentence = "Du må sende **alle** vedlegg *innen* [fristen](https://altinn.no).";

    assert_eq!(
        structure(json!([text(sentence), text("Neste tekst.")])),
        ["P Du må sende alle vedlegg innen fristen.", "P Neste tekst."]
    );
}

#[test]
fn a_divided_word_is_in_the_paragraph_that_it_is_a_part_of() {
    let sentence = "Se Reguleringsplanbestemmelser her";

    assert_eq!(
        structure(json!([in_column(2, field(sentence))]))
            .iter()
            .map(|part| part.replace('\u{ad}', ""))
            .collect::<Vec<_>>(),
        [format!("P {sentence}")]
    );
}

#[test]
fn a_label_its_help_text_and_the_answer_are_paragraphs_of_their_own() {
    let parts = |placement: Value| {
        let mut answer = field("42");
        answer["label"] = "Din **alder**".into();
        answer["description"] = "I dag".into();
        answer["labelPlacement"] = placement;

        structure(json!([answer, field("Neste")]))
    };

    for placement in [Value::Null, "beside".into()] {
        assert_eq!(
            parts(placement.clone()),
            ["P Din alder", "P I dag", "P 42", "P Neste"],
            "{placement}"
        );
    }
    assert_eq!(parts("sameLine".into()), ["P Din alder: 42", "P I dag", "P Neste"]);
}

#[test]
fn texts_beside_or_below_each_other_are_paragraphs_of_their_own() {
    let items = ["Ja", "Nei"].map(|label| json!({ "content": label, "isChosen": false }));
    let facts = ["Avsender", "Mottaker"].map(|label| json!({ "name": label, "value": "Kari" }));
    let transfer =
        json!({ "type": "transfer", "name": "a.pdf", "id": "ID 1", "status": "Sendt", "severity": "success" });
    let mut alert = notice("alert");
    alert["title"] = "Viktig".into();
    let mut group = group("plain", "", json!([field("Svar")]));
    group["description"] = "Om gruppen".into();

    for (block, expected) in [
        (
            choices(json!(items), true, false),
            vec!["Figure ○", "P Ja", "Figure ○", "P Nei"],
        ),
        (
            json!({ "type": "facts", "items": facts }),
            vec!["P Avsender:", "P Kari", "P Mottaker:", "P Kari"],
        ),
        (json!({ "type": "attachment", "name": "a.pdf" }), vec!["P a.pdf"]),
        (answered(transfer), vec!["P a.pdf", "P ID 1", "P Sendt"]),
        (
            json!({ "type": "signature", "signer": "Kari", "time": "I dag" }),
            vec!["P Kari", "P I dag"],
        ),
        (
            json!({ "type": "link", "content": "Lenke", "address": "https://altinn.no" }),
            vec!["P Lenke"],
        ),
        (
            json!({ "type": "html", "content": "<div>En</div><div>to</div>" }),
            vec!["P En", "P to"],
        ),
        (
            json!({ "type": "text", "content": "<blockquote>En <b>to</b></blockquote>" }),
            vec!["P En to"],
        ),
        (alert, vec!["P Viktig", "P Obs"]),
        (group, vec!["P Om gruppen", "P Svar"]),
    ] {
        assert_eq!(structure(json!([block])), expected);
    }
}

#[test]
fn a_text_alone_in_a_cell_is_in_the_cell_and_others_are_paragraphs() {
    let in_cell = |blocks: Value| structure(json!([table_with_one_cell(false, blocks)]));
    let mut answer = field("42");
    answer["label"] = "Alder".into();

    assert_eq!(in_cell(json!([text("Du **må** svare")])), ["Cell Du må svare"]);
    assert_eq!(in_cell(json!([field("Ja")])), ["Cell Ja"]);
    assert_eq!(in_cell(json!([text("Navn"), field("Kari")])), ["P Navn", "P Kari"]);
    assert_eq!(in_cell(json!([answer])), ["P Alder", "P 42"]);
    let mut heading = cell(json!([text("Tittel")]));
    heading["description"] = "Hjelp".into();
    let table = table_of("standard", vec![row(true, json!([heading]))]);
    assert_eq!(structure(json!([table])), ["P Tittel", "P Hjelp"]);
}

#[test]
fn a_pin_on_a_map_points_at_its_place() {
    let tile = json!({ "data": image_of_width(256), "x": 0, "y": 0 });
    let items = printed(json!([answered(json!({
        "type": "map", "width": 256, "height": 256, "tiles": [tile], "attribution": "",
        "markers": [{ "x": 64, "y": 192 }], "labels": [{ "content": "Her", "place": { "x": 64, "y": 192 } }],
    }))]));
    let [map, pin] = &items.iter().filter(|item| item.content == "image").collect::<Vec<_>>()[..] else {
        panic!("{items:?}");
    };

    // The map is a square, and the icon has some space below the point
    let size = map.right - map.left;
    assert!((pin.bottom - (map.top + size * 0.75)).abs() < 5.0, "{pin:?} {map:?}");
    let middle = f64::midpoint(pin.left, pin.right);
    assert_eq!(middle.round(), (map.left + size * 0.25).round());
    let label = find(&items, "Her");
    assert!(
        (f64::midpoint(label.left, label.right) - middle).abs() < 1.0,
        "{label:?}"
    );
    assert!(label.top > pin.bottom - 5.0);
}

#[test]
fn an_area_on_a_map_is_filled_and_a_line_is_not() {
    let line = json!([{ "x": 1, "y": 1 }, { "x": 200, "y": 1 }, { "x": 1, "y": 200 }]);
    let fills_of = |is_area: bool| {
        let map = json!({
            "type": "map", "width": 256, "height": 256, "tiles": [], "attribution": "",
            "shapes": [{ "lines": [line], "isArea": is_area }],
        });

        fills(json!([answered(map)])).len()
    };

    // The map itself has one color where there is no picture of it
    assert_eq!((fills_of(true), fills_of(false)), (2, 1));
}

#[test]
fn a_text_that_starts_with_a_number_keeps_it_wherever_it_is() {
    let mut compact = field("Ja");
    compact["label"] = "2. Virksomhet".into();
    compact["labelPlacement"] = "sameLine".into();

    for (block, expected) in [
        (
            json!({ "type": "heading", "level": 2, "content": "2. Virksomhet" }),
            "2.Virksomhet",
        ),
        (
            group("plain", "2. Virksomhet", json!([text("Innhold")])),
            "2.Virksomhet",
        ),
        (text("2. Virksomhet"), "2.Virksomhet"),
        (compact, "2.Virksomhet:Ja"),
    ] {
        let items = printed(json!([block]));
        let bottom = find(&items, "2.").bottom;
        let line = items.iter().filter(|item| item.bottom == bottom);

        assert_eq!(
            line.map(|item| item.content.replace(' ', "")).collect::<String>(),
            expected
        );
    }
}

#[test]
fn a_list_has_the_numbers_that_the_app_gives_it() {
    let numbers = |list: &str| {
        let items = printed(json!([text(list)]));
        let numbers = items.iter().filter(|item| item.content.ends_with('.'));

        numbers.map(|item| item.content.clone()).collect::<Vec<_>>()
    };

    assert_eq!(
        numbers(r#"<ol type="A" start="2"><li>x</li><li>x</li></ol>"#),
        ["B.", "C."]
    );
    assert_eq!(
        numbers(r#"<ol type="i"><li>x</li><li value="4">x</li></ol>"#),
        ["i.", "iv."]
    );
    assert_eq!(numbers("<ol reversed><li>x</li><li>x</li></ol>"), ["2.", "1."]);
    // HTML has no such number, so it does not count
    assert_eq!(numbers(r#"<ol><li value="2147483648">x</li></ol>"#), ["1."]);
}

#[test]
fn numbers_that_have_no_letters_are_digits() {
    let first = |kind: &str, start: &str| {
        let list = format!(r#"<ol type="{kind}" start="{start}"><li>x</li></ol>"#);
        let title = json!({ "type": "heading", "level": 2, "content": list });
        let [in_text, in_title] = [text(&list), title].map(|block| {
            let items = printed(json!([block]));

            find(&items[1..], "").content.trim_end_matches(" x").to_owned()
        });

        assert_eq!(in_text, in_title);
        in_text
    };

    assert_eq!(first("I", "3999"), "MMMCMXCIX.");
    assert_eq!(first("I", "4000"), "4000.");
    assert_eq!(first("i", "2147483647"), "2147483647.");
    assert_eq!([first("I", "0"), first("a", "0")], ["0.", "0."]);
    assert_eq!(first("a", "4000"), "ewv.");
    assert_eq!(first("I", "99999999999"), "I.");
}

#[test]
fn a_title_has_what_is_between_the_items_of_a_list() {
    let title = "<ol><li>Over</li>Mellom <b>fet</b><li></li><li>Under</li>Etter</ol>";
    let items = printed(json!([json!({ "type": "heading", "level": 2, "content": title })]));
    let lines = items[1..].chunk_by(|before, after| before.bottom == after.bottom);
    let line = |line: &[Printed]| {
        line.iter()
            .map(|item| item.content.replace(' ', ""))
            .collect::<String>()
    };

    assert_eq!(
        lines.map(line).collect::<Vec<_>>(),
        ["1.Over", "Mellomfet", "2.Under", "Etter"]
    );
}

#[test]
fn an_empty_list_is_a_gap() {
    let distance = |content: &str| space_between(&printed(json!([text(content)])), "Over", "Under");

    assert!(distance("Over<br><ul></ul>Under") > distance("Over<br>Under"));
}

#[test]
fn what_is_between_the_items_of_a_list_is_below_the_item_above_it() {
    let items = printed(json!([text(
        "<ul><li>Over</li>Mellom <b>fet</b><ul><li>Indre</li></ul><br><li>Under</li></ul>"
    )]));
    let [over, between, bold, inner, under] =
        ["Over", "Mellom", "fet", "Indre", "Under"].map(|content| find(&items, content));

    assert_eq!(over.left, between.left);
    assert_eq!(between.bottom, bold.bottom);
    assert!(over.bottom < between.top && between.bottom < inner.top && inner.bottom < under.top);
    assert!(inner.left > over.left);
    // The line break leaves an empty line
    assert!(
        under.top - inner.bottom > 1.5 * (inner.top - between.bottom),
        "{items:?}"
    );
}

#[test]
fn items_without_a_list_around_them_are_a_list_with_bullets() {
    let parts = |html: &str, show: fn(&str) -> Value| {
        let blocks = json!([show(html)]);
        let items = printed(blocks.clone());
        let pdf = String::from_utf8_lossy(&print_blocks(blocks).unwrap()).into_owned();
        let places = items.into_iter().map(|item| (item.content, item.left, item.top));

        (places.collect::<Vec<_>>(), pdf.matches("/S/LI").count())
    };
    let places: [fn(&str) -> Value; 3] = [
        text,
        |html| panel("Tittel", html),
        |html| {
            let mut alert = notice("alert");
            alert["content"] = html.into();

            alert
        },
    ];

    for show in places {
        for (without, with) in [
            ("<li>En</li> <li>To</li>", "<ul><li>En</li><li>To</li></ul>"),
            (
                "Over:<li>En</li><p></p><li>To</li>",
                "Over:<ul><li>En</li><li>To</li></ul>",
            ),
            ("<div><li>En</li></div>", "<div><ul><li>En</li></ul></div>"),
        ] {
            let expected = parts(with, show);

            assert!(expected.1 > 0);
            assert_eq!(parts(without, show), expected, "{without}");
        }
    }
}

#[test]
fn items_without_a_list_around_them_have_no_room_below() {
    let distance = |content: &str| space_between(&printed(json!([text(content)])), "Over", "Under");
    let to_next_line = distance("Over<br>Under");

    assert!((distance("<li>Over</li>Under") - to_next_line).abs() < 0.01);
    assert!(distance("<ul><li>Over</li></ul>Under") > to_next_line + 1.0);
}

#[test]
fn a_list_without_items_is_only_an_indented_text() {
    for tag in ["ul", "ol"] {
        let items = printed(json!([text(&format!(
            "Over<{tag}><br>Inne <b>fet</b><br>i<br></{tag}>Under"
        ))]));
        let contents: Vec<_> = items[1..].iter().map(|item| item.content.trim()).collect();

        assert_eq!(contents, ["Over", "Inne", "fet", "i", "Under"], "{tag}");
        assert_eq!(find(&items, "Inne").left, find(&items, "i").left, "{tag}");
        assert!(find(&items, "Inne").left > find(&items, "Over").left, "{tag}");
        let lines = printed(json!([text("Over<br>Inne")]));
        let distance = space_between(&items, "Over", "Inne") - space_between(&lines, "Over", "Inne");
        assert!(distance.abs() < 0.01, "{tag}: {distance}");
    }
}

#[test]
fn what_is_before_the_first_item_of_a_list_is_above_the_items() {
    let contents = |html: &str| {
        let items = printed(json!([text(html)]));

        items[1..]
            .iter()
            .map(|item| item.content.trim().to_owned())
            .collect::<Vec<_>>()
    };

    let items = printed(json!([text("Over<ul>Inne<br><br><li>En</li></ul>")]));
    assert_eq!(
        space_between(&items, "Inne", "En"),
        space_between(&items, "Over", "Inne")
    );
    assert_eq!(contents("<ul><br><br><li>En</li></ul>"), ["•", "En"]);
    assert_eq!(contents("<ul>Inne<li>En</li></ul>"), ["Inne", "•", "En"]);
    assert_eq!(contents("<ol><li></li>Inne<br><li>En</li></ol>"), ["Inne", "1.", "En"]);
}

#[test]
fn a_title_has_all_the_text_of_a_list() {
    for (list, expected) in [
        ("<ul>Bare <b>tekst</b></ul>", vec!["Bare", "tekst"]),
        ("<ol><br>Inne<li>En</li></ol>", vec!["Inne", "1. En"]),
    ] {
        let title = json!({ "type": "heading", "level": 2, "content": list });
        let items = printed(json!([title]));
        let contents: Vec<_> = items[1..].iter().map(|item| item.content.trim()).collect();

        assert_eq!(contents, expected);
    }
}

#[test]
fn parts_and_terms_are_on_lines_of_their_own() {
    for (html, is_indented) in [
        ("<div>Over</div><div></div><div>Under</div>", false),
        ("<dl><dt>Over</dt><dt>Under</dt></dl>", false),
        ("<dl><dt>Over</dt><dd>Under</dd></dl>", true),
    ] {
        let items = printed(json!([text(html)]));
        let lines = printed(json!([text("Over<br>Under")]));

        let distance = space_between(&items, "Over", "Under") - space_between(&lines, "Over", "Under");
        assert!(distance.abs() < 0.01, "{html}: {distance}");
        assert_eq!(
            find(&items, "Under").left > find(&items, "Over").left,
            is_indented,
            "{html}"
        );
    }
}

#[test]
fn an_empty_paragraph_takes_no_room() {
    let distance = |upper: &str| {
        let items = printed(json!([text(upper), text("Under")]));

        space_between(&items, "Over", "Under")
    };

    assert_eq!(
        distance("<p>Til<ul><li>Over</li></ul></p>"),
        distance("<p>Til</p><ul><li>Over</li></ul>")
    );
}

#[test]
fn an_empty_text_with_a_width_keeps_its_place_in_a_line_but_is_no_line_of_its_own() {
    let half = |mut block: Value| {
        block["width"] = 6.into();
        block
    };
    let without = printed(json!([field("Over"), half(field("Under")), half(field("Ved siden"))]));
    let with = printed(json!([
        field("Over"),
        half(text("")),
        half(field("Ved siden")),
        half(text("")),
        field("Under"),
    ]));

    assert_eq!(find(&with, "Ved siden").left, find(&without, "Ved siden").left);
    assert_eq!(
        space_between(&with, "Ved siden", "Under"),
        space_between(&without, "Over", "Under"),
    );
}

#[test]
fn text_in_quotation_tags_has_the_quotation_marks_of_the_language() {
    let quoted = |language: &str| {
        let mut document: Value = serde_json::from_slice(&document_with(json!([text("<q>Ord</q>")]))).unwrap();
        document["language"] = language.into();
        let printed = laid_out(document.to_string().as_bytes());

        find(
            &items_in(&printed.pages()[0].frame),
            if language == "en" { "“" } else { "«" },
        )
        .content
        .clone()
    };

    assert_eq!((quoted("nb"), quoted("en")), ("«Ord»".into(), "“Ord”".into()));
}

#[test]
fn a_web_page_is_not_read_as_markdown() {
    let page = "<html><head><style>\n  p { margin: 0 }\n\n    b { color: red }\n</style></head>\n<body>\n\n    <p>Svar</p>\n5 * 3 * 2</body></html>";
    let items = printed(json!([json!({ "type": "html", "content": page })]));

    assert_eq!(
        items
            .iter()
            .skip(1)
            .map(|item| item.content.as_str())
            .collect::<Vec<_>>(),
        ["Svar", "5 * 3 * 2"]
    );
}

#[test]
fn the_title_of_a_web_page_in_a_text_is_not_shown() {
    let items = printed(json!([text(
        "<html><head><title>Fane</title></head><body>Tekst</body></html>"
    )]));

    assert!(items.iter().all(|item| item.content != "Fane"), "{items:?}");
    find(&items, "Tekst");
}

#[test]
fn a_heading_in_a_text_is_right_above_the_text_below_it() {
    let items = printed(json!([text("Først<h3>Over</h3>Under")]));
    let alone = printed(json!([text("### Over"), text("Under")]));

    assert!(space_between(&items, "Over", "Under") < 8.0);
    assert!(space_between(&alone, "Over", "Under") > 12.0);
}

#[test]
fn small_print_can_be_read() {
    let items = printed(json!([text("Tekst <sub>liten</sub>")]));

    assert!(find(&items, "liten").size / find(&items, "Tekst").size > 0.8);
}

#[test]
fn text_can_be_in_the_middle() {
    let items = printed(json!([text("Til venstre<center>Midt</center>")]));

    assert!(find(&items, "Midt").left > find(&items, "Til venstre").left + 100.0);
}

#[test]
fn the_title_of_an_alert_is_not_a_heading() {
    let title_size = |title: &str| {
        let mut alert = notice("alert");
        alert["title"] = title.into();

        find(&printed(json!([alert])), "Viktig").size
    };

    assert_eq!(title_size("<h1>Viktig</h1>"), title_size("Viktig"));
    let mut alert = notice("alert");
    alert["title"] = "<h1>Viktig</h1>".into();
    assert_eq!(structure(json!([alert])), ["P Viktig", "P Obs"]);
}

fn panel(title: &str, text: &str) -> Value {
    let mut panel = notice("panel");
    panel["title"] = title.into();
    panel["content"] = text.into();

    panel
}

#[test]
fn the_title_of_a_panel_is_a_heading_below_the_one_it_is_under() {
    for title in ["Viktig", "**Viktig**", "# Viktig", "#### Viktig"] {
        let group = group("plain", "Gruppe", json!([panel(title, "Obs")]));

        assert_eq!(
            structure(json!([panel(title, "Obs"), group])),
            ["H2 Viktig", "P Obs", "H2 Gruppe", "H3 Viktig", "P Obs"],
            "{title}"
        );
    }
}

#[test]
fn headings_in_a_panel_are_below_its_title_and_what_is_after_it_is_not() {
    let blocks = json!([panel("Viktig", "# Over\n\n### Under\n\nObs"), text("### Etter")]);

    assert_eq!(
        structure(group("panel", "Gruppe", blocks.clone())["blocks"].clone()),
        ["H2 Viktig", "H3 Over", "H4 Under", "P Obs", "H2 Etter"]
    );
    assert_eq!(
        structure(json!([group("panel", "Gruppe", blocks)])),
        ["H2 Gruppe", "H3 Viktig", "H4 Over", "H5 Under", "P Obs", "H3 Etter"]
    );
}

#[test]
fn headings_in_a_notice_do_not_stop_the_pdf() {
    let mut alert = panel("Viktig", "# Inni");
    alert["kind"] = "alert".into();

    for notice in [
        panel("", "# Inni"),
        alert,
        panel("En\n\nto", "# Inni"),
        panel("En\n\n# Inni", "Obs"),
    ] {
        for after in [text("### Etter"), panel("Etter", "Obs")] {
            let blocks = json!([text("## Over"), notice, after]);

            assert_is_pdf(print_blocks(blocks.clone()));
            let headings: Vec<_> = structure(blocks)
                .into_iter()
                .filter(|part| part.starts_with('H'))
                .collect();
            assert_eq!(headings, ["H2 Over", "H3 Inni", "H3 Etter"]);
        }
    }
}

#[test]
fn the_title_of_a_panel_is_a_heading_only_when_it_is_a_single_paragraph_or_heading() {
    for (title, expected) in [
        ("En\n\nto", vec!["P En", "P to"]),
        ("<div><p>En</p><p>to</p></div>", vec!["P En", "P to"]),
        ("> En\n>\n> to", vec!["P En", "P to"]),
        (
            "Se <table><tr><td>En</td><td>to</td></tr></table>",
            vec!["P Se", "Cell En", "Cell to"],
        ),
    ] {
        let parts = structure(json!([panel(title, "Obs")]));

        assert_eq!(parts, [expected, vec!["P Obs"]].concat(), "{title}");
    }
    assert_is_pdf(print_blocks(json!([panel("![](bilde.png)", "Obs"), panel("", "Obs")])));
}

#[test]
fn a_list_in_the_title_of_a_panel_has_its_numbers_and_the_text_between_its_items() {
    let title = r#"<ol start="3" reversed><li>En</li>Mellom<li value="8">To</li></ol>"#;
    let contents = |block: Value| {
        let items = printed(json!([block]));

        items.into_iter().map(|item| item.content).collect::<Vec<_>>()
    };
    let mut without_icon = panel(title, "Obs");
    without_icon["hasNoIcon"] = true.into();

    assert_eq!(
        contents(without_icon),
        [contents(text(title)), vec!["Obs".into()]].concat()
    );
}

#[test]
fn nothing_is_a_heading_in_the_heading_rows_of_a_table() {
    let heading = json!({ "type": "heading", "level": 2, "content": "Viktig" });

    for block in [
        panel("Viktig", "Obs"),
        panel("### Viktig", "Obs"),
        heading,
        text("### Viktig"),
        text("<h3>Viktig</h3>Obs"),
    ] {
        let in_row = |is_header: bool| {
            let table = table_with_one_cell(is_header, json!([block]));

            structure(json!([table, text("### Etter")]))
        };
        let (in_heading, in_cell) = (in_row(true), in_row(false));

        assert_eq!((&*in_heading[0], &*in_cell[0]), ("P Viktig", "H2 Viktig"), "{block}");
        assert_eq!(in_heading.last().unwrap(), "H2 Etter", "{block}");
    }
}

#[test]
fn a_heading_in_the_heading_row_of_a_table_keeps_its_look() {
    for heading in [panel("Viktig", "Obs"), text("<h3>Viktig</h3>Obs")] {
        let look = |is_header: bool| {
            let items = printed(json!([table_with_one_cell(is_header, json!([heading]))]));
            let title = find(&items, "Viktig");

            (
                (title.size, title.weight, title.right - title.left),
                space_between(&items, "Viktig", "Obs"),
            )
        };
        let ((in_heading, space_in_heading), (in_cell, space_in_cell)) = (look(true), look(false));

        assert_eq!(in_heading, in_cell);
        // The text below is bolder in a heading row, and its letters a little higher
        assert!((space_in_heading - space_in_cell).abs() < 0.2);
    }
}

#[test]
fn headings_below_the_sixth_level_are_at_the_sixth() {
    let headings = (2..10).map(|level| json!({ "type": "heading", "level": level, "content": "Tittel" }));
    let levels = structure(headings.collect());

    assert_eq!(
        levels.iter().map(|part| &part[..2]).collect::<Vec<_>>(),
        ["H2", "H3", "H4", "H5", "H6", "H6", "H6", "H6"]
    );
}

#[test]
fn the_title_of_a_panel_looks_the_same_whether_it_is_a_heading_or_text() {
    let look = |block: Value| {
        let items = printed(json!([block]));
        let title = find(&items, "Viktig");

        (
            title.size,
            title.weight,
            title.right - title.left,
            space_between(&items, "Viktig", "Obs"),
        )
    };

    // A title with several paragraphs is text
    assert_eq!(look(panel("Viktig", "Obs")), look(panel("En\n\nViktig", "Obs")));
}

#[test]
fn the_title_of_a_panel_that_is_a_heading_in_markdown_looks_like_one_of_its_own_level() {
    let look = |block: Value| {
        let items = printed(json!([block]));
        let title = find(&items, "Viktig");

        (title.size, title.weight, title.right - title.left)
    };

    assert_eq!(look(panel("#### Viktig", "Obs")), look(text("#### Viktig")));
}

#[test]
fn the_icon_of_a_notice_says_to_a_screen_reader_what_the_app_says() {
    for kind in ["alert", "panel"] {
        let parts = |alt: Option<&str>| {
            let mut notice = notice(kind);
            notice["iconAlt"] = alt.into();

            structure(json!([notice]))
        };

        assert_eq!(parts(Some("Advarsel")), ["Figure Advarsel", "P Obs"], "{kind}");
        for alt in [None, Some("")] {
            assert_eq!(parts(alt), ["P Obs"], "{kind}");
        }
    }
}

#[test]
fn a_link_in_an_alert_has_the_color_of_the_alert() {
    let link_color = |kind: &str| {
        let mut notice = notice(kind);
        notice["content"] = "[Lenke](https://altinn.no)".into();
        notice["severity"] = "warning".into();

        find(&printed(json!([notice, text("[Etter](https://altinn.no)")])), "Lenke")
            .color
            .clone()
    };
    let ordinary = find(&printed(json!([text("[Lenke](https://altinn.no)")])), "Lenke")
        .color
        .clone();

    assert_eq!(link_color("panel"), ordinary);
    assert_ne!(link_color("alert"), ordinary);
    let mut alert = notice("alert");
    alert["severity"] = "warning".into();
    let after = printed(json!([alert, text("[Etter](https://altinn.no)")]));
    assert_eq!(find(&after, "Etter").color, ordinary);
}

#[test]
fn answers_and_boxes_that_fit_on_one_page_are_not_split() {
    let lines = |count: usize| [vec!["Rad"; count - 1], vec!["Siste"]].concat();
    let answer = |count: usize| field(&lines(count).join("\n"));
    let mut alert = notice("alert");
    alert["content"] = lines(20).join("<br>").into();
    let list = list(&lines(15));
    let items: Vec<_> = lines(15)
        .iter()
        .map(|line| json!({ "content": line, "isChosen": true }))
        .collect();
    let choices = choices(items.into(), false, false);
    for block in [
        answer(20),
        alert,
        list,
        choices,
        group("box", "Boks", json!([text(&lines(20).join("<br>"))])),
        group("page", "Side", json!([text(&lines(20).join("<br>"))])),
        group("accordion", "Mer", json!([text(&lines(20).join("<br>"))])),
    ] {
        let pages = printed_pages(json!([text_of_height(0.8), block]));

        assert_eq!(
            (pages_with(&pages, "Rad"), pages_with(&pages, "Siste")),
            (vec![2], vec![2]),
            "{block}"
        );
    }

    let pages = printed_pages(json!([text_of_height(0.8), answer(100)]));
    assert_eq!(pages_with(&pages, "Rad")[0], 1);
}

#[test]
fn what_is_longer_than_a_page_is_split_also_in_a_column() {
    let answers = |count: usize| vec![field("Rad"); count];
    let rows = vec![row(false, json!([cell(json!([field("Rad")]))])); 40];
    for (mut block, count) in [
        (field(&vec!["Rad"; 75].join("\n")), 75),
        (table_of("standard", rows), 40),
        (group("page", "Side", answers(40).into()), 40),
    ] {
        block["width"] = 6.into();
        let pages = printed_pages(json!([text_of_height(0.4), block]));

        assert_eq!(pages.len(), 2, "{block}");
        assert_eq!(
            pages.iter().flatten().filter(|item| item.content == "Rad").count(),
            count,
            "{block}"
        );
        for items in pages {
            let lines: Vec<_> = items.iter().filter(|item| item.content == "Rad").collect();

            assert!(
                lines.is_sorted_by(|above, below| below.top - above.top > 8.0),
                "{lines:?}"
            );
            assert!(lines.iter().all(|line| line.bottom < 842.0 - 54.0), "{lines:?}");
        }
    }
}

#[test]
fn a_line_with_only_headings_goes_with_what_is_below_it() {
    let heading = || json!({ "type": "heading", "level": 2, "content": "Overskrift" });
    let is_left_alone = |line: &[Value]| {
        (45..65).any(|lines| {
            let above = text(&vec!["Fyll"; lines].join("<br>"));
            let blocks = [&[above], line, &[field("Innhold")]].concat();
            let pages = printed_pages(blocks.into());

            pages_with(&pages, "Overskrift") != pages_with(&pages, "Innhold")
        })
    };

    for line in [
        vec![in_column(12, heading())],
        vec![in_column(6, heading())],
        vec![in_column(6, text("### Overskrift"))],
        vec![in_column(6, text("")), in_column(6, heading())],
        vec![in_column(6, heading()), in_column(6, heading())],
    ] {
        assert!(!is_left_alone(&line), "{line:?}");
    }
    // What is beside the heading is what it is for
    assert!(is_left_alone(&[in_column(6, heading()), in_column(6, field("Svar"))]));
}

#[test]
fn a_map_is_on_the_same_page_as_who_made_it() {
    let tile = json!({ "data": image_of_width(256) });
    let map =
        answered(json!({ "type": "map", "width": 650, "height": 100, "tiles": [tile], "attribution": "Kartverket" }));

    for lines in 45..65 {
        let above = text(&vec!["Fyll"; lines].join("<br>"));
        let pages = printed_pages(json!([above, map]));

        assert_eq!(pages_with(&pages, "image"), pages_with(&pages, "Kartverket"), "{lines}");
    }
}

#[test]
fn a_signature_is_on_one_page() {
    let signature = json!({ "type": "signature", "signer": "Kari", "time": "Signert" });
    for lines in 45..65 {
        let above = text(&vec!["Fyll"; lines].join("<br>"));
        let pages = printed_pages(json!([above, signature]));

        assert_eq!(pages_with(&pages, "Kari"), pages_with(&pages, "Signert"), "{lines}");
    }
}

#[test]
fn a_line_between_parts_goes_with_the_part_below_it_and_is_not_at_the_top_of_a_page() {
    let divider = json!({ "type": "divider" });
    let heading = json!({ "type": "heading", "level": 2, "content": "Overskrift" });
    let lines = |blocks: Value| {
        let document = compiled(blocks);

        document
            .pages()
            .iter()
            .map(|page| count_lines(&page.frame))
            .collect::<Vec<_>>()
    };
    let tall = field(&["Rad"; 30].join("\n"));

    assert_eq!(lines(json!([text("Over"), divider, text("Under")])), [1]);
    assert_eq!(lines(json!([text_of_height(0.8), divider, tall])), [0, 0]);
    // Below a heading, which has moved with it, it is no longer at the top
    assert_eq!(lines(json!([text_of_height(0.8), heading, divider, tall])), [0, 1]);
    let pages = printed_pages(json!([text_of_height(0.8), heading, divider, tall]));
    assert_eq!(pages_with(&pages, "Overskrift"), [2]);
}

#[test]
fn a_row_at_the_top_of_a_page_has_neither_a_line_nor_a_space_above_it() {
    let rows = |is_nested: bool, rows: Value| json!({ "type": "rows", "isNested": is_nested, "items": rows });
    let tall = field(&["Rad"; 20].join("\n"));

    for is_nested in [true, false] {
        let new_row = printed_pages(json!([rows(is_nested, json!([[text_of_height(0.8)], [tall]]))]));
        let same_row = printed_pages(json!([rows(is_nested, json!([[text_of_height(0.8), tall]]))]));

        assert_eq!(new_row[1][0].top, same_row[1][0].top, "{is_nested}");
    }
    let lines = |first: Value, second: Value| -> Vec<usize> {
        let document = compiled(json!([rows(false, json!([[first], [second]]))]));

        document.pages().iter().map(|page| count_lines(&page.frame)).collect()
    };
    assert_eq!(lines(text("En"), text("To")), [1]);
    assert_eq!(lines(text_of_height(0.8), tall), [0, 0]);
}

#[test]
fn a_text_that_is_nothing_but_a_heading_goes_with_what_is_below_it() {
    let tall = field(&["Rad"; 30].join("\n"));
    let pages = printed_pages(json!([text_of_height(0.8), text("### Overskrift"), tall]));

    assert_eq!(pages_with(&pages, "Overskrift"), [2]);
}

fn count_lines(frame: &Frame) -> usize {
    let count = |item: &FrameItem| match item {
        FrameItem::Group(group) => count_lines(&group.frame),
        FrameItem::Shape(..) => 1,
        _ => 0,
    };

    frame.items().map(|(_, item)| count(item)).sum()
}

#[test]
fn a_page_break_before_the_first_thing_in_a_frame_is_before_the_title() {
    for frame in ["plain", "page", "panel"] {
        let mut first = text("Innhold");
        first["breakBefore"] = true.into();
        let pages = printed_pages(json!([text("Før"), group(frame, "Tittel", json!([first]))]));

        assert_eq!(pages.len(), 2, "{frame}");
        assert_eq!(
            (pages_with(&pages, "Tittel"), pages_with(&pages, "Innhold")),
            (vec![2], vec![2]),
            "{frame}"
        );
    }
}

#[test]
fn a_page_break_is_also_before_the_title_when_the_first_line_starts_with_room() {
    for width in [6, 12] {
        let mut room = text("");
        room["width"] = 6.into();
        let mut first = text("Innhold");
        first["width"] = width.into();
        first["breakBefore"] = true.into();
        let pages = printed_pages(json!([text("Før"), group("plain", "Tittel", json!([room, first]))]));

        assert_eq!(
            (pages_with(&pages, "Tittel"), pages_with(&pages, "Innhold")),
            (vec![2], vec![2]),
            "{width}"
        );
    }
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
fn a_row_of_a_table_in_a_text_starts_in_the_first_column_also_after_a_shorter_one() {
    let items = printed(json!([text(
        "<table><tr><td>Oslo</td></tr><tr><td>Bergen</td><td>Bodø</td></tr></table>"
    )]));

    assert!(find(&items, "Bergen").top > find(&items, "Oslo").bottom);
    assert_eq!(find(&items, "Bergen").left, find(&items, "Oslo").left);
    assert_eq!(find(&items, "Bodø").top, find(&items, "Bergen").top);
}

#[test]
fn a_cell_of_a_table_in_a_text_spans_the_columns_that_it_says() {
    let second_column = |span: &str| {
        let items = printed(json!([text(&format!(
            "<table><tr><td colspan='{span}'>Opplysninger om søkeren</td></tr>\
             <tr><td>Navn</td><td>Kari</td></tr></table>"
        ))]));

        find(&items, "K").left - find(&items, "Opplysninger").right
    };

    for several_columns in ["2", "18446744073709551615"] {
        assert!(second_column(several_columns) < 0.0, "{several_columns}");
    }
    for one_column in ["1", "0", "to"] {
        assert!(second_column(one_column) > 0.0, "{one_column}");
    }
}

#[test]
fn a_long_word_stays_in_its_column() {
    let word = "Organisasjonsnummer";
    let in_row = |is_header: bool| {
        let cells: Vec<_> = (0..10).map(|_| cell(json!([text(word)]))).collect();

        table_of("standard", vec![row(is_header, cells.into())])
    };

    for (block, edge) in [
        (in_row(true), column_edge(12)),
        (in_row(false), column_edge(12)),
        (in_column(1, field(word)), column_edge(1)),
        (in_column(2, field("kari_nordmann@kommunen.no")), column_edge(2)),
    ] {
        assert!(right_edge(json!([block])) < edge, "{block}");
    }
    // There is a space to break the line at instead
    let mut wide = field("Fire ord og organisasjonsnummer");
    wide["width"] = 3.into();
    let items = printed(json!([wide]));
    assert!(
        items.iter().any(|item| item.content.ends_with("organisasjonsnummer")),
        "{items:?}"
    );
}

#[test]
fn a_long_word_of_any_length_stays_in_its_column() {
    // Few words are wider for their length
    let words: Vec<_> = (5..60)
        .map(|length| "KOMMUNE".repeat(9)[..length].to_string())
        .collect();
    let beside = |word: &str| {
        let mut field = field(word);
        field["label"] = word.into();
        field["labelPlacement"] = "beside".into();
        field
    };
    let heading = |word: &str| json!({ "type": "heading", "level": 1, "content": word });
    let in_table = |word: &str| table_of("standard", vec![one_cell_row(word)]);
    let blocks: [&dyn Fn(&str) -> Value; 4] = [&field, &heading, &beside, &in_table];

    for width in [3, 5] {
        for block in blocks {
            let blocks = words.iter().map(|word| in_column(width, block(word)));

            // They would otherwise be beside each other
            let blocks: Vec<_> = blocks.flat_map(|block| [block, in_column(12, text(""))]).collect();
            assert!(right_edge(blocks.into()) < column_edge(width), "{width}");
        }
    }
}

#[test]
fn a_word_of_any_length_stays_in_its_place() {
    let in_frame = |frame: &str, word: &str| group(frame, word, json!([field(word)]));
    let with_text = |mut block: Value, word: &str| {
        block["title"] = word.into();
        block["content"] = word.into();
        block
    };
    let two_choices = |word: &str, is_row: bool| {
        let items = [word, word].map(|label| json!({ "content": label, "isChosen": true }));

        choices(json!(items), false, is_row)
    };
    let fact = |word: &str| json!({ "name": word, "value": word });
    let places: [(&str, Show, f64); 23] = [
        ("answer", &|word| field(word), 0.0),
        (
            "heading",
            &|word| json!({ "type": "heading", "level": 1, "content": word }),
            0.0,
        ),
        ("Markdown heading", &|word| text(&format!("# {word}")), 0.0),
        ("heading in a text", &|word| text(&format!("# {word}\n\nTekst")), 0.0),
        ("list", &|word| list(&[word]), 0.0),
        (
            "list in a text",
            &|word| with_text(notice("panel"), &format!("- {word}")),
            11.0,
        ),
        ("numbered list", &|word| text(&format!("1000. {word}")), 0.0),
        ("terms", &|word| text(&format!("<dl><dd>{word}</dd></dl>")), 0.0),
        ("quote", &|word| text(&format!("> {word}\n> Tekst")), 7.4),
        (
            "table in a text",
            &|word| {
                text(&format!(
                    "<table><tr><td>{word}</td><td>{word}</td><td>{word}</td><td>{word}</td></tr></table>"
                ))
            },
            2.0,
        ),
        ("panel", &|word| with_text(notice("panel"), word), 11.0),
        ("alert", &|word| with_text(notice("alert"), word), 11.0),
        ("outlined", &|word| in_frame("outlined", word), 8.0),
        ("panel of a group", &|word| in_frame("panel", word), 11.0),
        ("indented", &|word| in_frame("indented", word), 0.0),
        ("box", &|word| in_frame("box", word), 0.0),
        ("accordion", &|word| in_frame("accordion", word), 9.0),
        ("page of a form", &|word| in_frame("page", word), 6.0),
        (
            "rows in rows",
            &|word| json!({ "type": "rows", "items": [[field(word)]], "isNested": true }),
            8.0,
        ),
        ("choices", &|word| two_choices(word, false), 0.0),
        ("choices in a row", &|word| two_choices(word, true), 0.0),
        ("file", &|word| json!({ "type": "attachment", "name": word }), 0.0),
        (
            "facts",
            &|word| json!({ "type": "facts", "hasStrongValues": true, "items": [fact(word)] }),
            0.0,
        ),
    ];

    for (name, place, inset) in places {
        let blocks = (5..45).map(|length| place(&LETTER.repeat(length))).collect();
        let edge = right_edge(json!([in_column(3, group("plain", "", blocks))]));
        let limit = column_edge(3) - inset;

        assert!(edge < limit + 0.1, "{name}: {edge} is beyond {limit}");
    }
    let words = || (70..130).step_by(2).map(|length| LETTER.repeat(length));
    assert!(right_edge(words().map(|word| field(&word)).collect()) < column_edge(12) + 0.1);
    assert!(right_edge(words().map(|word| text(&word)).collect()) < 54.0 + 44.0 * 7.4 + 0.1);
}

/// What there is on the page when a block is in a table cell with so many points for its content, and an answer is beside it.
fn printed_in_cell(block: &Value, width: f64) -> Vec<Printed> {
    const INSET: f64 = 5.0;

    let part = (width + 2.0 * INSET) / 487.276;
    let cells = json!([cell(json!([block])), cell(json!([field("Nabo")]))]);
    let mut table = table_of("standard", vec![row(false, cells)]);
    table["widths"] = json!([part, 1.0 - part]);
    let mut items = printed(json!([table]));
    let neighbor = items.pop().unwrap();

    assert_eq!(neighbor.content, "Nabo");
    for item in &items {
        assert!(
            item.right < neighbor.left - 2.0 * INSET + 0.1,
            "{width}: {item:?} in {block}"
        );
    }
    items
}

#[test]
fn a_word_is_divided_exactly_when_its_line_is_too_narrow_in_every_kind_of_block() {
    /// More than any block takes of the line beside its text.
    const MOST_AROUND: f64 = 100.0;
    const PRECISION: f64 = 0.25;

    let group_of = |frame: &str, title: &str, answer: &str| group(frame, title, json!([field(answer)]));
    let notice_with = |kind: &str, name: &str, content: &str| {
        let mut notice = notice(kind);
        notice["content"] = "Obs".into();
        notice[name] = content.into();
        notice
    };
    let mut without_icon = notice("alert");
    without_icon["hasNoIcon"] = true.into();
    let file = |name: &str| json!({ "type": "attachment", "name": name });
    let choice = json!({ "isChosen": true });
    let places: [(&str, Show); 26] = [
        ("answer", &|word| field(word)),
        ("text", &|word| text(word)),
        (
            "heading",
            &|word| json!({ "type": "heading", "level": 1, "content": word }),
        ),
        (
            "Markdown heading",
            &|word| json!({ "type": "heading", "level": 3, "content": format!("# {word}") }),
        ),
        ("heading in a text", &|word| text(&format!("# {word}\n\nTekst"))),
        ("terms", &|word| text(&format!("<dl><dd>{word}</dd></dl>"))),
        ("quotation", &|word| text(&format!("<blockquote>{word}</blockquote>"))),
        ("two quotations", &|word| {
            text(&format!("<blockquote><blockquote>{word}</blockquote></blockquote>"))
        }),
        ("Panel", &|word| notice_with("panel", "content", word)),
        ("title of a Panel", &|word| notice_with("panel", "title", word)),
        ("title in paragraphs", &|word| {
            notice_with("panel", "title", &format!("Viktig\n\n{word}"))
        }),
        ("Alert", &|word| notice_with("alert", "content", word)),
        ("title of an Alert", &|word| notice_with("alert", "title", word)),
        ("Alert without an icon", &|word| {
            let mut notice = without_icon.clone();
            notice["content"] = word.into();
            notice
        }),
        ("outlined", &|word| group_of("outlined", "", word)),
        ("title of outlined", &|word| group_of("outlined", word, "Svar")),
        ("panel of a group", &|word| group_of("panel", "", word)),
        ("indented", &|word| group_of("indented", "", word)),
        ("title of indented", &|word| group_of("indented", word, "Svar")),
        ("box", &|word| group_of("box", "", word)),
        ("title of dense", &|word| group_of("box", word, "Svar")),
        ("accordion", &|word| group_of("accordion", "", word)),
        ("page of a form", &|word| group_of("page", "", word)),
        ("frame in a frame", &|word| {
            group("panel", "", json!([group_of("outlined", "", word)]))
        }),
        ("choice", &|word| {
            let mut choice = choice.clone();
            choice["content"] = word.into();
            choices(json!([choice]), true, false)
        }),
        ("file", &|word| file(word)),
    ];

    let characters = &fonts().characters;
    for (name, place) in places {
        let find_whole = |word: &str, width: f64| {
            let items = printed_in_cell(&place(word), width);

            items.into_iter().find(|item| item.content == word)
        };

        // An address is always measured by Typst
        let address = "www.WWWWWWWWWWWW";
        let whole = find_whole(address, 380.0).unwrap();
        let needed = whole.right - whole.left;
        let (mut too_narrow, mut enough) = (needed - 1.0, needed + MOST_AROUND);
        while enough - too_narrow > PRECISION {
            let middle = (too_narrow + enough) / 2.0;
            if find_whole(address, middle).is_some() {
                enough = middle;
            } else {
                too_narrow = middle;
            }
        }
        let around = enough - needed;

        // The text is only in one piece when the estimate says that the word fits
        let word = "WWWWWWWWWWWW";
        let sentence = format!("a {word}");
        let estimated = characters.width(word) * whole.size * 1.04 + around;
        assert!(
            find_whole(&sentence, estimated + 2.0 * PRECISION).is_some(),
            "{name}: the line is wider"
        );
        assert!(
            find_whole(&sentence, estimated - 2.0 * PRECISION).is_none(),
            "{name}: the line is narrower"
        );
    }
}

#[test]
fn words_that_are_read_from_right_to_left_are_in_that_order_when_one_is_bold() {
    for source in ["שלום **עולם**", "**مرحبا** بالعالم"] {
        let places = |width: usize, block: Value| -> Vec<_> {
            let items = printed(json!([in_column(width, block)]));

            items.into_iter().map(|item| (item.content, item.left)).collect()
        };
        let mut panel = notice("panel");
        panel["title"] = source.into();
        for (block, width) in [
            (text(source), 2),
            (json!({ "type": "heading", "level": 1, "content": source }), 3),
            (panel, 4),
        ] {
            // On the whole width of the page there is no doubt that it fits
            assert_eq!(places(width, block.clone()), places(12, block), "{source}");
        }
    }
}

#[test]
fn a_long_file_name_does_not_reach_the_status_beside_it() {
    /// The space between the name and the text of the status.
    const GAP: f64 = 6.0 + 5.0;

    for length in 5..45 {
        let transfer = json!({ "type": "transfer", "name": LETTER.repeat(length), "id": LETTER.repeat(length), "status": "Klar til nedlasting", "severity": "success" });
        let file = answered(transfer);
        let items = printed(json!([in_column(5, file)]));
        let status = find(&items, "Klar").left;

        assert!(
            items
                .iter()
                .all(|item| item.content.starts_with("Klar") || item.right < status - GAP + 0.1),
            "{items:?}"
        );
    }
}

#[test]
fn a_word_in_the_smaller_text_of_a_table_of_files_is_not_divided_when_it_fits() {
    const INSET: f64 = 4.0;

    let word = "WWWWWWWWWWWW";
    let needed = fonts().characters.width(word) * 7.4 * 1.04;
    let part = (needed + 1.0 + 2.0 * INSET) / 487.276;
    let sentence = format!("a {word}");
    let cells = json!([cell(json!([field(&sentence)])), cell(json!([]))]);
    let mut table = table_of("files", vec![row(false, cells)]);
    table["widths"] = json!([part, 1.0 - part]);
    let items = printed(json!([table]));

    assert!(items.iter().any(|item| item.content == sentence), "{items:?}");
}

#[test]
fn a_long_label_on_a_map_stays_in_its_box() {
    let label = json!({ "content": LETTER.repeat(60), "place": { "x": 325, "y": 150 } });
    let map = answered(
        json!({ "type": "map", "width": 650, "height": 300, "tiles": [], "labels": [label], "attribution": "" }),
    );
    let items = printed(json!([map]));
    let lines: Vec<_> = items.iter().filter(|item| item.content.contains(LETTER)).collect();

    assert!(
        lines.len() > 1 && lines.iter().all(|line| line.right - line.left < 154.1),
        "{items:?}"
    );
}

#[test]
fn long_words_around_the_form_stay_in_their_places() {
    let printed = |length: usize| {
        let mut document: Value = serde_json::from_slice(&document_with(json!([]))).unwrap();
        document["heading"] = "6".repeat(length).into();
        document["logo"] = json!({ "data": image_of_width(90), "size": "small", "owner": "7".repeat(length) });
        document["footer"] = json!({ "title": "8".repeat(length), "reference": "Referanse" });
        let printed = laid_out(document.to_string().as_bytes());

        items_in(&printed.pages()[0].frame)
    };

    for length in (50..130).step_by(4) {
        let items = printed(length);
        let reference = find(&items, " ID").left;
        for item in &items {
            let limit = if item.content.starts_with('8') {
                reference
            } else {
                541.4
            };
            assert!(item.right < limit, "{length}: {item:?}");
        }
    }
}

#[test]
fn only_words_of_a_language_get_a_hyphen_where_they_are_divided() {
    let divided = |value: &str| {
        let blocks = json!([in_column(2, field(value))]);
        assert!(right_edge(blocks.clone()) < column_edge(2), "{value}");
        let items = printed(blocks);
        let answer = &items[items.iter().position(|item| item.content == "Test").unwrap() + 1..];

        answer.iter().map(|item| item.content.as_str()).collect::<String>()
    };

    for value in [
        "12345678901234567890123456789",
        "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
        "QWxsZSBtZW5uZXNrZXIgZXIg",
        "2administrasjonsavdelingen",
        "1-2-3-4-5-6-7-8-9-1-2-3-4-5-6-7-8-9",
        "administrasjonsavdelingen@organisasjonsnummer.no",
        "/saksbehandlingsinformasjon/",
        "https://www.altinn.no/saksbehandlingsinformasjon",
        "altinn.no/saksbehandlingsinformasjon",
        "Администрацияобразования",
        "______________________________",
        "............................................................",
        "????????????????????????????????????????????????????????????",
        "avdeling............................................................",
        "------------------------------------------------",
        "Sak\u{a0}etter\u{a0}barnelova\u{a0}om\u{a0}foreldreansvar",
    ] {
        assert_eq!(divided(value), value);
    }
    // Typst never starts a line with a full stop, not even after a space. The space where a line ends is left out.
    assert_eq!(divided("123456789012345678 .pdf"), "123456789012345678.pdf");
    assert_eq!(divided("123456789012345678 ........"), "123456789012345678........");
    // With one soft hyphen where a line ends, a reader finds the word when it is searched for
    for (word, with_hyphen) in [
        ("(organisasjonsnummeret).", "(organisasjonsnum\u{ad}meret)."),
        ("forsikrings\u{ad}formidlere", "forsikrings\u{ad}formidlere"),
        ("forsik\u{ad}ringsformidlere", "forsik\u{ad}ringsformidlere"),
    ] {
        assert_eq!(divided(word), with_hyphen);
    }
    // Not everything with a slash is an address
    for word in ["og/organisasjonsnummeret", "1.2/organisasjonsnummeret"] {
        assert!(divided(word).contains('\u{ad}'), "{word}");
    }
}

#[test]
fn a_word_is_first_divided_at_the_hyphens_that_it_has() {
    for word in ["Forsikrings-formidlere", "Forsikrings\u{ad}formidlere"] {
        let items = printed(json!([in_column(2, field(word))]));

        assert!(items.iter().any(|item| item.content == "formidlere"), "{items:?}");
    }
    // But they are only seen where a line ends
    let items = printed(json!([in_column(2, field("Forsik\u{ad}ring"))]));
    assert!(items.iter().all(|item| item.content != "\u{ad}"), "{items:?}");
}

#[test]
fn each_line_of_a_long_number_is_one_text_and_full() {
    let items = printed(json!([field(&"1234567890".repeat(100))]));
    let lines: Vec<_> = items.iter().filter(|item| item.content.len() > 50).collect();
    let (_, full) = lines.split_last().unwrap();

    assert!(lines.is_sorted_by(|above, below| above.top < below.top), "{items:?}");
    assert!(full.iter().all(|line| line.right > column_edge(12) - 5.0), "{items:?}");
    assert_eq!(lines.iter().map(|line| line.content.len()).sum::<usize>(), 1000);
}

#[test]
fn a_long_word_is_a_part_of_the_heading_for_a_screen_reader() {
    let word = "Reguleringsplanbestemmelser";
    let mut panel = notice("panel");
    panel["title"] = word.into();
    for heading in [word, &format!("# {word}")]
        .map(|text| json!({ "type": "heading", "level": 1, "content": text }))
        .into_iter()
        .chain([panel])
    {
        let pdf = print_blocks(json!([in_column(2, heading)])).unwrap();
        // The bookmark has it after "/Title"
        let title = format!("/T({word})");

        assert!(pdf.windows(title.len()).any(|bytes| bytes == title.as_bytes()));
    }
}

#[test]
fn a_document_with_one_long_word_as_its_name_has_a_title() {
    let mut document: Value = serde_json::from_slice(&document_with(json!([]))).unwrap();
    document["name"] = "Reguleringsplanbestemmelsesendringssøknad".into();

    // PDF/UA requires it
    assert_is_pdf(print(&fonts(), document.to_string().as_bytes()));
}

#[test]
fn a_part_that_is_too_wide_for_a_line_starts_beside_the_one_before() {
    let path = format!("/{}", "8".repeat(40));
    let items = printed(json!([in_column(2, field(&path))]));

    assert!(items.iter().any(|item| item.content.starts_with("/8888")), "{items:?}");
}

#[test]
fn a_word_in_a_column_that_has_no_room_has_a_character_on_each_line() {
    let cells: Vec<_> = (0..50).map(|_| cell(json!([field("888888")]))).collect();
    let items = printed(json!([table_of("standard", vec![row(false, cells.into())])]));

    assert_eq!(
        items.iter().filter(|item| item.content == "8").count(),
        50 * 6,
        "{items:?}"
    );
}

#[test]
fn words_that_are_read_from_right_to_left_are_in_that_order() {
    let places = |width: usize, phrase: &str| {
        let items = printed(json!([in_column(width, field(phrase))]));

        items
            .into_iter()
            .map(|item| (item.content, item.left, item.top))
            .collect::<Vec<_>>()
    };
    for phrase in [
        "مرحبا بالعالم",
        "في اللَّيْلِ",
        "العربية 12345",
        "12345 العربية",
        "العربية avdeling",
    ] {
        // On the whole width of the page there is no doubt that it fits
        assert_eq!(places(2, phrase), places(12, phrase), "{phrase}");
    }

    // On more than one line, too
    let items = printed(json!([in_column(2, field("العربية anna@altinn.no"))]));
    assert!(items.iter().any(|item| item.content == "anna@altinn.no"), "{items:?}");
    let items = printed(json!([in_column(2, field("العربية 12345"))]));
    assert!(find(&items, "12345").left < find(&items, "ا").left, "{items:?}");
}

#[test]
fn what_is_beside_words_that_are_read_from_right_to_left_stays_in_its_column() {
    for (width, digits) in [(2, 17), (12, 117)] {
        let blocks = json!([in_column(width, field(&format!("{} العربية", "8".repeat(digits))))]);
        let items = printed(blocks.clone());
        let printed: usize = items.iter().map(|item| item.content.matches('8').count()).sum();

        assert!(right_edge(blocks) < column_edge(width), "{items:?}");
        assert_eq!(printed, digits, "{items:?}");
    }
}

#[test]
fn a_short_word_in_a_table_stays_in_its_cell_also_in_a_heading_a_list_or_a_quotation() {
    let heading = |source: &str| json!({ "type": "heading", "level": 1, "content": source });
    let blocks = [
        heading("WWWW"),
        heading("# WWWW"),
        text("# WWWW"),
        list(&["WWWW"]),
        text("- WWWW"),
        text("88. WWWW"),
        text("<blockquote>WWWW</blockquote>"),
        text("<dl><dd>WWWW</dd></dl>"),
        json!({ "type": "attachment", "name": "WWWW" }),
        choices(json!([{ "content": "WWWW" }]), true, false),
        json!({ "type": "notice", "kind": "alert", "severity": "info", "content": "WWW" }),
        group("outlined", "", json!([field("WWWW")])),
    ];
    for block in blocks {
        let cells: Vec<_> = (0..10).map(|_| cell(json!([block]))).collect();
        let edge = right_edge(json!([table_of("standard", vec![row(false, cells.into())])]));

        assert!(edge < column_edge(12) - 5.0, "{block}: {edge}");
    }
}

#[test]
fn a_date_is_only_divided_when_there_is_no_other_place() {
    // The widths of the columns are those of a table with as many
    for (value, columns, date) in [
        ("Undertegnet 18.09.2026 av organisasjonssjefen", 6, "18.09.2026"),
        ("Undertegnet\u{a0}18.09.2026\u{a0}av\u{a0}sjefen", 6, "18.09.2026"),
        (
            "Beløpet\u{a0}er\u{a0}1\u{a0}234\u{a0}567,50\u{a0}kr",
            6,
            "1\u{a0}234\u{a0}567,50",
        ),
        ("altinn.no/saksbehandling/2026-09-18/oversikt", 6, "2026-09-18"),
        ("Fra 18.09.2026", 9, "18.09.2026"),
        ("1234-5678-9012-3456-7890", 9, "9012-3456"),
        ("Kr 1\u{a0}234\u{a0}567,50", 9, "1\u{a0}234\u{a0}567,50"),
        ("3\u{a0}005\u{a0}102\u{a0}323,54", 11, "323,54"),
        ("3\u{a0}005\u{a0}102\u{a0}323,5406", 8, "323,5406"),
    ] {
        let cells: Vec<_> = (0..columns).map(|_| cell(json!([field(value)]))).collect();
        let items = printed(json!([table_of("standard", vec![row(false, cells.into())])]));

        assert!(items.iter().any(|item| item.content.contains(date)), "{items:?}");
    }
}

#[test]
fn a_logo_wider_than_the_page_is_shown_in_full() {
    let mut document: Value = serde_json::from_slice(&document_with(json!([]))).unwrap();
    document["logo"] = json!({ "data": image_of_width(900), "size": "small" });
    let printed = laid_out(document.to_string().as_bytes());

    let logo = items_in(&printed.pages()[0].frame).remove(0);
    let width = logo.right - logo.left;
    assert!(width < 488.0, "{width}");
    let ratio = width / (logo.bottom - logo.top);
    assert_eq!((logo.content.as_str(), ratio.round()), ("image", 100.0));
}

#[test]
fn a_row_that_cannot_be_changed_is_gray() {
    let mut read_only = one_cell_row("Celle");
    read_only["isReadOnly"] = true.into();

    assert!(fills(json!([table_of("grid", vec![one_cell_row("Celle")])])).is_empty());
    assert_eq!(fills(json!([table_of("grid", vec![read_only])])).len(), 1);
}

#[test]
fn choices_have_a_box_each_that_says_whether_it_is_chosen() {
    let two_choices = |is_row: bool| {
        let items = json!([{ "content": "Ja", "isChosen": true }, { "content": "Nei" }]);

        choices(items, false, is_row)
    };
    let is_on_one_line = |is_row: bool| {
        let items = printed(json!([two_choices(is_row)]));
        assert_eq!(items.iter().filter(|item| item.content == "image").count(), 2);

        find(&items, "Ja").top == find(&items, "Nei").top
    };

    assert!(is_on_one_line(true) && !is_on_one_line(false));
}

#[test]
fn the_box_of_a_choice_says_to_a_screen_reader_what_the_app_says() {
    let parts = |is_single: bool, texts: Value| {
        let items = json!([{ "content": "Ja", "isChosen": true }, { "content": "Nei" }]);
        let mut block = choices(items, is_single, false);
        block["answer"]["chosenAlt"] = texts[0].clone();
        block["answer"]["notChosenAlt"] = texts[1].clone();

        structure(json!([block]))
    };

    for is_single in [true, false] {
        assert_eq!(
            parts(is_single, json!(["Valgt", "Ikke valgt"])),
            ["Figure Valgt", "P Ja", "Figure Ikke valgt", "P Nei"]
        );
    }
    // PDF/UA requires a text, also when the app has none
    for texts in [json!([null, null]), json!(["", ""])] {
        assert_eq!(parts(true, texts.clone()), ["Figure ◉", "P Ja", "Figure ○", "P Nei"]);
        assert_eq!(parts(false, texts), ["Figure ☑", "P Ja", "Figure ☐", "P Nei"]);
    }
}

#[test]
fn a_help_text_is_below_a_short_answer_and_above_a_long_one() {
    let is_above_help = |answer: &str| {
        let mut field = field(answer);
        field["label"] = "Navn".into();
        field["description"] = "Hjelp".into();
        field["labelPlacement"] = "sameLine".into();
        let items = printed(json!([field]));

        find(&items, "Svar").top < find(&items, "Hjelp").top
    };

    assert!(is_above_help("Svar"));
    assert!(!is_above_help(&"Svar ".repeat(30)));
}

#[test]
fn a_help_text_in_a_heading_is_smaller_than_the_heading() {
    let mut cell = cell(json!([text("Tittel")]));
    cell["description"] = "Hjelp".into();
    let items = printed(json!([table_of("standard", vec![row(true, json!([cell]))])]));
    let (title, help) = (find(&items, "Tittel"), find(&items, "Hjelp"));

    assert!(help.size < title.size && help.weight < title.weight);
    assert!(help.top - title.bottom < GAP_WITHIN);
}

#[test]
fn a_web_address_is_not_divided_when_it_fits_on_the_next_line() {
    let address = "www.altinn.no/hjelp";
    for words in 10..30 {
        let before = "ord ".repeat(words);
        let link = format!("{before}[{address}](https://{address})");
        let items = printed(json!([text(&link), field(&format!("{before}{before}{address}"))]));

        assert_eq!(
            items.iter().filter(|item| item.content == address).count(),
            2,
            "{items:?}"
        );
    }
}

#[test]
fn a_web_address_longer_than_a_line_is_divided() {
    let address = format!("https://altinn.no{}", "/produsentnummerregisteret".repeat(6));
    let link = text(&format!("Se [{address}]({address})"));

    assert!(right_edge(json!([link])) < column_edge(12));
    assert!(right_edge(json!([in_column(2, field(&address))])) < column_edge(2));
}

#[test]
fn the_footer_looks_like_the_rest_of_the_document() {
    let items = printed_with_footer(json!({ "title": "Bunntekst" }));

    assert_eq!(find(&items, "Bunntekst").size, look::TEXT_SIZE);
}

#[test]
fn a_long_name_in_the_footer_is_whole_and_apart_from_the_text_and_the_edge_of_the_paper() {
    // More than nine pages, since the number of the last one is wider
    let mut blocks = vec![text(&["Fyll"; 80].join("<br>"))];
    for _ in 0..9 {
        let mut next_page = text("Fyll");
        next_page["breakBefore"] = true.into();
        blocks.push(next_page);
    }
    let pages_with_name = |words: usize| {
        let name = "virksomhet ".repeat(words);
        let document = json!({
            "language": "nb",
            "name": "Test",
            "footer": { "title": name, "generated": "25.12.2026 22:10", "reference": "b7c7346c19af" },
            "blocks": blocks,
        });
        let printed = laid_out(document.to_string().as_bytes());

        printed
            .pages()
            .iter()
            .map(|page| items_in(&page.frame))
            .collect::<Vec<_>>()
    };
    let lines_of_name = |page: &[Printed]| -> Vec<f64> {
        let lines = page.iter().filter(|item| item.content.starts_with("virksomhet"));

        lines.map(|item| item.bottom).collect()
    };
    let last_text = |page: &[Printed]| {
        let texts = page.iter().filter(|item| item.content == "Fyll");

        texts.map(|item| item.bottom).fold(0.0, f64::max)
    };

    let short = pages_with_name(1);
    let (text_above_short, lines) = (last_text(&short[0]), lines_of_name(&short[0]));
    assert_eq!(lines.len(), 1);
    let mut numbers_of_lines = Vec::new();
    for words in 6..36 {
        let pages = pages_with_name(words);
        for page in &pages {
            let lines = lines_of_name(page);
            assert!(lines.last().unwrap() + 5.0 < 841.9, "{words}: {lines:?}");
            assert!(lines[0] - last_text(page) > 27.0, "{words}: {lines:?}");
        }
        let lines = lines_of_name(&pages[0]);
        if lines.len() <= 2 {
            assert_eq!(last_text(&pages[0]), text_above_short, "{words}");
        }
        numbers_of_lines.push(lines.len());
    }
    numbers_of_lines.dedup();
    assert!(numbers_of_lines.starts_with(&[1, 2, 3, 4]), "{numbers_of_lines:?}");
}

#[test]
fn the_colors_in_the_footer_have_enough_contrast() {
    /// The least that WCAG AA allows for text of this size.
    const LEAST: f64 = 4.5;

    // As WCAG defines it
    let contrast_to_white = |color: &str| {
        let parts = color.trim_start_matches("Rgb(").split(", ").take(3).map(|part| {
            let part: f64 = part.parse().unwrap();

            if part <= 0.04045 {
                part / 12.92
            } else {
                ((part + 0.055) / 1.055).powf(2.4)
            }
        });
        let light: f64 = parts
            .zip([0.2126, 0.7152, 0.0722])
            .map(|(part, share)| part * share)
            .sum();

        1.05 / (light + 0.05)
    };
    let items = printed_with_footer(json!({ "notice": "Obs", "reference": "b7c7346c19af" }));

    for text in ["Obs", "ID:"] {
        let item = items.iter().find(|item| item.content.contains(text)).unwrap();

        assert!(contrast_to_white(&item.color) >= LEAST, "{item:?}");
    }
}

#[test]
fn a_document_has_page_numbers_unless_it_is_a_preview() {
    let numbers = |footer: Value| {
        let mut second = text("Tekst");
        second["breakBefore"] = true.into();
        let document = json!({ "language": "nb", "name": "Test", "footer": footer, "blocks": [text("Tekst"), second] });
        let last_text = |page: &typst_layout::Page| items_in(&page.frame).pop().unwrap().content;

        laid_out(document.to_string().as_bytes())
            .pages()
            .iter()
            .map(last_text)
            .collect::<Vec<_>>()
    };

    assert_eq!(numbers(json!({ "title": "Bunntekst" })), ["1 / 2", "2 / 2"]);
    assert_eq!(numbers(json!({ "notice": "Forhåndsvisning" })), ["Forhåndsvisning"; 2]);
}

#[test]
fn a_document_that_is_not_json_is_an_error() {
    assert!(print(&Fonts::new(Vec::new()), b"ikke json").is_err());
}
