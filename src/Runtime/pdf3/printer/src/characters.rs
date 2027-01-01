use std::borrow::Cow;

use typst::text::{Coverage, Font, is_default_ignorable};
use unicode_normalization::char::is_combining_mark;
use unicode_segmentation::UnicodeSegmentation;

/// The characters that each font has. Users can type any character, and PDF/A refuses a document that shows one no font
/// has.
pub struct Characters {
    coverages: Vec<Coverage>,
}

impl Characters {
    pub fn of(fonts: &[Font]) -> Self {
        Self {
            coverages: fonts.iter().map(|font| font.info().coverage.clone()).collect(),
        }
    }

    /// Replaces the characters that cannot be shown.
    pub fn printable_text(&self, text: &str) -> String {
        text.graphemes(true).map(|cluster| self.printable(cluster)).collect()
    }

    /// Without the accents and joiners when the cluster as a whole cannot be shown.
    fn printable<'a>(&self, cluster: &'a str) -> Cow<'a, str> {
        // Text that is copied from elsewhere can have these. A browser does not break the line at them, and Typst would
        // also spread out the words before.
        if matches!(cluster, "\u{2028}" | "\u{2029}") {
            return Cow::Borrowed(" ");
        }
        // No font has a tab, which keeps the columns apart in what is copied from a spreadsheet
        if cluster == "\t" {
            return Cow::Borrowed("    ");
        }
        // PDF/A does not allow these in a text, also when a font has them
        if matches!(cluster, "\0" | "\u{feff}") {
            return Cow::Borrowed("");
        }
        if self.is_printable(cluster) {
            return Cow::Borrowed(cluster);
        }

        cluster
            .chars()
            .filter(|&character| {
                !character.is_control() && !is_default_ignorable(character) && !is_combining_mark(character)
            })
            .map(|character| {
                if self.coverages.iter().any(|font| has(font, character)) {
                    character
                } else {
                    char::REPLACEMENT_CHARACTER
                }
            })
            .collect()
    }

    /// Whether one font has every character in the cluster, since a font shows a cluster as a whole.
    fn is_printable(&self, cluster: &str) -> bool {
        if matches!(cluster, "\n" | "\r\n") {
            return true;
        }

        self.coverages.iter().any(|font| {
            cluster
                .chars()
                .filter(|&character| !is_joiner(character))
                .all(|character| has(font, character))
        })
    }
}

fn has(font: &Coverage, character: char) -> bool {
    !is_private(character) && font.contains(character.into())
}

/// Characters inside a cluster that say how to show it, and that fonts need not have.
const fn is_joiner(character: char) -> bool {
    matches!(character, '\u{200c}' | '\u{200d}' | '\u{fe00}'..='\u{fe0f}')
}

/// Characters whose meaning depends on the font, such as the bullets in text copied from Word. PDF/A does not allow them.
const fn is_private(character: char) -> bool {
    matches!(character, '\u{e000}'..='\u{f8ff}' | '\u{f0000}'..='\u{10ffff}')
}

#[cfg(test)]
mod tests {
    use super::*;

    /// With one font that has "ae" and an accent, and another that has "o" and characters that PDF/A does not allow.
    fn printable(text: &str) -> String {
        let fonts = ["ae\u{301}\u{1f468}\u{1f469}", "o\u{f0b7}\0\u{feff}"];
        let coverages = fonts.map(|characters| Coverage::from_vec(characters.chars().map(u32::from).collect()));

        let characters = Characters {
            coverages: coverages.into(),
        };

        characters.printable_text(text)
    }

    #[test]
    fn a_character_that_no_font_has_is_replaced() {
        assert_eq!(printable("aqe"), "a\u{fffd}e");
    }

    #[test]
    fn a_character_with_an_accent_from_another_font_loses_the_accent() {
        assert_eq!(printable("e\u{301}o\u{301}"), "e\u{301}o");
    }

    #[test]
    fn joined_characters_need_no_font_with_the_joiner() {
        assert_eq!(printable("\u{1f468}\u{200d}\u{1f469}"), "\u{1f468}\u{200d}\u{1f469}");
    }

    #[test]
    fn private_characters_are_replaced_even_when_a_font_has_them() {
        assert_eq!(printable("\u{f0b7}a"), "\u{fffd}a");
    }

    #[test]
    fn characters_that_pdf_a_does_not_allow_are_removed_even_when_a_font_has_them() {
        assert_eq!(printable("\u{feff}a\u{feff}o\0"), "ao");
    }

    #[test]
    fn separators_of_lines_and_paragraphs_are_spaces() {
        assert_eq!(printable("a\u{2028}e\u{2029}o"), "a e o");
    }

    #[test]
    fn a_tab_is_a_gap() {
        assert_eq!(printable("a\te"), "a    e");
    }

    #[test]
    fn line_breaks_stay_and_other_control_characters_go() {
        assert_eq!(printable("a\n\u{1}e\r\no"), "a\ne\r\no");
    }
}
