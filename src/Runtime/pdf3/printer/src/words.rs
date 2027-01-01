//! Plain text, where what is too wide for its line is divided, such as a long number, address or word. Typst would print
//! it beside the line.

use std::{cell::LazyCell, sync::LazyLock};

use icu_segmenter::{LineSegmenter, LineSegmenterBorrowed, options::LineBreakOptions};
use typst::{
    diag::SourceResult,
    engine::Engine,
    foundations::{
        Content, Label, NativeElement, NativeFunc, Packed, Recipe, Selector, Smart::Custom, StyleChain, Transformation,
        func,
    },
    introspection::Locator,
    layout::{Abs, Axes, Frame, InlineElem, InlineItem, Region, Size},
    model::ParbreakElem,
    syntax::Span,
    text::{Lang, LinebreakElem, TextElem},
    utils::PicoStr,
};
use typst_layout::layout_frame;
use unicode_segmentation::UnicodeSegmentation;

use crate::context::Context;

/// Text without formatting, whatever it looks like.
pub fn text(text: &str, at: Context) -> Content {
    let text = at.printable(text);
    let surely_fits = |word: &str| {
        /// Typst prints some words so much wider than their letters are, such as "Fjell" with the shape that "l" has here.
        const MARGIN: f64 = 1.04;
        let width = at.shared.fonts.characters.width(word) * at.text_size;

        !is_address(word) && width * MARGIN <= at.line_width
    };
    if surely_fits(&text) {
        return TextElem::packed(text);
    }
    let parts = if text.contains(is_right_to_left) {
        // Typst would show the words from left to right if they were divided one by one
        vec![text.as_str()]
    } else {
        split(&text)
    };
    if parts.iter().all(|part| surely_fits(part.trim_end())) {
        return TextElem::packed(text);
    }
    let parts = parts.into_iter().flat_map(|part| {
        let (word, space) = part.split_at(part.trim_end().len());
        let word = if surely_fits(word) {
            TextElem::packed(word)
        } else if at.is_in_heading {
            divisible_in_heading(word)
        } else {
            divisible(word)
        };

        [word, TextElem::packed(space)]
    });

    Content::sequence(parts)
}

/// Plain text that can have several lines, as answers can.
pub fn lines(content: &str, at: Context) -> Content {
    /// The time that Typst needs for a paragraph grows with the square of its lines.
    const MOST_IN_PARAGRAPH: usize = 100;

    let mut lines = Vec::new();
    for (index, line) in content.split('\n').enumerate() {
        if index > 0 {
            lines.push(LinebreakElem::shared().clone());
            if index % MOST_IN_PARAGRAPH == 0 {
                // Looks like the line break alone, which Typst ignores at the end of a paragraph
                lines.push(ParbreakElem::shared().clone());
            }
        }
        lines.push(text(line, at));
    }

    Content::sequence(lines)
}

/// A hyphen that is only seen at the end of a line.
const SOFT_HYPHEN: char = '\u{ad}';

/// Splits a text where Typst can end a line, but keeps a web address whole, which Typst divides anywhere.
fn split(text: &str) -> Vec<&str> {
    static SEGMENTER: LazyLock<LineSegmenterBorrowed> =
        LazyLock::new(|| LineSegmenter::new_lstm(LineBreakOptions::default()));

    let mut parts = Vec::new();
    let mut start = 0;
    for end in SEGMENTER.segment_str(text) {
        let part = &text[start..end];
        let goes_on = part.ends_with(SOFT_HYPHEN) || is_address(part) && !part.ends_with(char::is_whitespace);
        if !part.is_empty() && (!goes_on || end == text.len()) {
            parts.push(part);
            start = end;
        }
    }

    parts
}

/// Whether there is a web address in the text, also one that starts with the name of a server, such as "altinn.no/skjema".
fn is_address(text: &str) -> bool {
    let is_server = |word: &str| {
        word.split_once('/')
            .and_then(|(name, _)| name.rsplit_once('.'))
            .is_some_and(|(_, end)| end.starts_with(char::is_alphabetic))
    };

    text.contains("://") || text.contains("www.") || text.split_whitespace().any(is_server)
}

/// Whether the character is Arabic, Hebrew or in a script like them.
fn is_right_to_left(character: char) -> bool {
    matches!(character, '\u{590}'..='\u{8ff}' | '\u{fb1d}'..='\u{fdff}' | '\u{fe70}'..='\u{feff}')
}

/// A word that is divided if it turns out to be wider than its line.
fn divisible(word: &str) -> Content {
    InlineElem::layouter(Packed::new(TextElem::new(word.into())), lay_out).pack()
}

/// The same in a heading, where it is still a text to what reads the content, such as the bookmarks. Typst needs more time and
/// memory for it.
fn divisible_in_heading(word: &str) -> Content {
    let label = Label::new(PicoStr::constant("word")).expect("it has characters");
    let rule = Recipe::new(
        Some(Selector::Label(label)),
        Transformation::Func(divided::func()),
        Span::detached(),
    );

    TextElem::packed(word).labelled(label).styled(rule)
}

#[func]
fn divided(word: Content) -> Content {
    divisible(&word.plain_text())
}

/// The pieces of the word that each fill a line, which Typst can end a line after. It knows here how wide the line is and how
/// the text looks.
fn lay_out(
    word: &Packed<TextElem>,
    engine: &mut Engine,
    _: Locator,
    styles: StyleChain,
    line: Size,
) -> SourceResult<Vec<InlineItem>> {
    /// More bytes than a line has room for, for each em, so that only the start of a very long text is measured.
    const MOST: f64 = 40.0;

    let word = word.text.as_str();
    let most = (line.x / styles.resolve(TextElem::size) * MOST) as usize;
    let endless = Region::new(Size::splat(Abs::inf()), Axes::splat(false));
    let mut lay_out = |text: &str, has_hyphen: bool| {
        // The space where a line ends is not seen
        let text = text.trim_end_matches(' ');
        let has_hyphen = has_hyphen || text.ends_with(SOFT_HYPHEN);
        let letters = TextElem::packed(text.replace(SOFT_HYPHEN, ""));
        // Typst has a soft hyphen as the text of the one that is seen. With another style, this one is not a part of the last
        // letter, and a reader finds the word.
        let hyphen = has_hyphen.then(|| TextElem::packed(SOFT_HYPHEN).set(TextElem::hyphenate, Custom(true)));
        let piece = Content::sequence([Some(letters), hyphen].into_iter().flatten());

        // A text needs no place of its own. With the same one, Typst only lays out a repeated word the first time.
        layout_frame(engine, &piece, Locator::root(), styles, endless)
    };
    let fits = |frame: &Frame| line.x.fits(frame.width());

    let places = LazyCell::new(|| places(word, styles.get(TextElem::lang)));
    let mut pieces = Vec::new();
    let mut start = 0;
    while start < word.len() {
        let limit = start.saturating_add(most);
        if word.len() <= limit {
            let rest = lay_out(&word[start..], false)?;
            if fits(&rest) {
                pieces.push(InlineItem::Frame(rest));
                break;
            }
        }
        let cut = places.iter().find_map(|(ends, has_hyphen)| {
            let near = &ends[ends.partition_point(|&end| end <= start)..ends.partition_point(|&end| end <= limit)];
            let mut widest = None;
            let count = near.partition_point(|&end| {
                let piece = lay_out(&word[start..end], *has_hyphen).ok().filter(fits);
                let is_fitting = piece.is_some();
                widest = piece.map(|piece| (end, piece)).or(widest.take());
                is_fitting
            });
            let (end, piece) = widest?;
            // What is too wide for a line of its own starts on this one
            let next = near.get(count).copied().unwrap_or(word.len());

            (next <= limit && lay_out(&word[end..next], false).is_ok_and(|next| fits(&next))).then_some((end, piece))
        });
        let (end, piece) = match cut {
            Some(cut) => cut,
            // The line is too narrow for a single character
            None => {
                let character = word[start..].graphemes(true).next().map_or(1, str::len);

                (start + character, lay_out(&word[start..start + character], false)?)
            }
        };
        pieces.push(InlineItem::Frame(piece));
        start = end;
    }

    Ok(pieces)
}

/// Where the word can be divided, with the best kinds of places first, and whether a hyphen is added there.
fn places(word: &str, language: Lang) -> Vec<(Vec<usize>, bool)> {
    let ends = |is_place: &dyn Fn(char, bool) -> bool| {
        let mut before = None;
        let ends = word.char_indices().filter_map(|(index, character)| {
            let end = index + character.len_utf8();
            let after = word[end..].chars().next();
            let is_in_number = [before, after]
                .iter()
                .all(|beside| beside.is_some_and(|c| c.is_ascii_digit()));
            before = Some(character);

            is_place(character, is_in_number).then_some(end)
        });

        ends.collect::<Vec<_>>()
    };
    let is_end_of_part = |character: char| character.is_whitespace() || "@._/\\-&=?,;:+\u{ad}".contains(character);
    let characters = word
        .grapheme_indices(true)
        .map(|(index, character)| index + character.len())
        .collect();

    let mut end = 0;
    let line_ends = split(word).into_iter().map(|part| {
        end += part.len();
        end
    });

    vec![
        // There are such only in texts that are read from right to left
        (line_ends.collect(), false),
        // Between two digits it is in a date, a time or an amount
        (
            ends(&|character, is_in_number| is_end_of_part(character) && !is_in_number),
            false,
        ),
        (syllables(word, language), true),
        (ends(&|character, _| character.is_whitespace()), false),
        (ends(&|character, _| is_end_of_part(character)), false),
        (characters, false),
    ]
}

/// Where the syllables of the word end. A number, a code or an address has none, since a hyphen would look like a part of it.
fn syllables(word: &str, language: Lang) -> Vec<usize> {
    let is_around_word = |character: char| character.is_whitespace() || ".,;:!?()[]«»“”‘’\"'-–…".contains(character);
    let letters = word.trim_matches(is_around_word);
    let is_word = letters
        .chars()
        .all(|character| character.is_alphabetic() || character == SOFT_HYPHEN)
        && letters.chars().skip(1).all(|character| !character.is_uppercase());
    let language = language
        .as_str()
        .as_bytes()
        .try_into()
        .ok()
        .and_then(hypher::Lang::from_iso);
    let Some(language) = language.filter(|_| is_word) else {
        return Vec::new();
    };

    let mut end = word.find(letters).unwrap_or_default();
    let mut ends = Vec::new();
    for part in letters.split_inclusive(SOFT_HYPHEN) {
        for syllable in hypher::hyphenate(part, language) {
            end += syllable.len();
            ends.push(end);
        }
        ends.pop();
    }

    ends
}
