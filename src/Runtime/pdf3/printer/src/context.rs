//! Where in the document something is, which decides what it looks like and how much room it has.

use std::{cell::RefCell, num::NonZeroUsize};

use crate::{fonts::Fonts, look::LINE_WIDTH};

/// What all places in a document have in common.
pub struct Shared<'a> {
    pub fonts: &'a Fonts,
}

#[derive(Clone, Copy)]
pub struct Context<'a> {
    pub shared: &'a Shared<'a>,
    pub outline: &'a Outline,
    /// How wide a line is, in points.
    pub line_width: f64,
}

impl<'a> Context<'a> {
    pub fn new(shared: &'a Shared, outline: &'a Outline) -> Self {
        Self {
            shared,
            outline,
            line_width: LINE_WIDTH,
        }
    }

    pub fn with_width(self, line_width: f64) -> Self {
        Self { line_width, ..self }
    }

    /// The text with characters that can be printed.
    pub fn printable(self, text: &str) -> String {
        self.shared.fonts.characters.printable_text(text)
    }
}

/// The levels of the headings that have been so far. PDF/UA allows no level to be skipped, so the level of a heading in the
/// PDF comes from the headings that it is under, and the one that the app chose only says which those are.
#[derive(Default)]
pub struct Outline {
    levels: RefCell<Vec<usize>>,
}

impl Outline {
    /// The level in the PDF of the next heading.
    pub fn add(&self, level: usize) -> NonZeroUsize {
        /// PDF has no headings below this level.
        const LOWEST: usize = 6;

        let mut levels = self.levels.borrow_mut();
        levels.retain(|&above| above < level);
        let number = levels.len();
        levels.push(level);

        NonZeroUsize::MIN.saturating_add(number.min(LOWEST - 1))
    }
}
