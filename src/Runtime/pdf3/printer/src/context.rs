//! Where in the document something is.

use crate::fonts::Fonts;

/// What all places in a document have in common.
pub struct Shared<'a> {
    pub fonts: &'a Fonts,
}

#[derive(Clone, Copy)]
pub struct Context<'a> {
    pub shared: &'a Shared<'a>,
}

impl<'a> Context<'a> {
    pub fn new(shared: &'a Shared) -> Self {
        Self { shared }
    }

    /// The text with characters that can be printed.
    pub fn printable(self, text: &str) -> String {
        self.shared.fonts.characters.printable_text(text)
    }
}
