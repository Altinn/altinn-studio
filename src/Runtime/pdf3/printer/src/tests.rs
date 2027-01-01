//! What documents look like when they are printed, and what is in the structure for screen readers.

use serde_json::{Value, json};
use typst::{
    foundations::{Bytes, Content, NativeElement, StyleChain},
    introspection::{Introspector, Location, Tag},
    layout::{Frame, FrameItem},
    model::{HeadingElem, ParElem, TableCell},
    pdf::ArtifactElem,
    text::{Font, TextItem},
    visualize::ImageElem,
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
    right: f64,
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
                right: x + text.width().to_pt(),
                top: y - text.size.to_pt(),
                bottom: y,
            }),
            FrameItem::Image(_, size, _) => items.push(Printed {
                content: "image".into(),
                left: x,
                right: x + size.x.to_pt(),
                top: y,
                bottom: y + size.y.to_pt(),
            }),
            _ => {}
        }
    }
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

/// A field with only an answer.
fn answered(answer: Value) -> Value {
    json!({ "type": "field", "answer": answer })
}

fn field(value: &str) -> Value {
    answered(json!({ "type": "value", "content": value }))
}

fn assert_is_pdf(result: Result<Vec<u8>, Unprintable>) {
    let pdf = result.unwrap();
    assert!(pdf.starts_with(b"%PDF"));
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
fn a_document_that_is_not_json_is_an_error() {
    assert!(print(&Fonts::new(Vec::new()), b"ikke json").is_err());
}
