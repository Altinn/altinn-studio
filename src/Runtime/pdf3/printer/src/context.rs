//! Where in the document something is, which decides what it looks like and how much room it has.

use std::{cell::RefCell, num::NonZeroUsize};

use crate::{
    Unprintable,
    document::GroupKind,
    fonts::Fonts,
    look::{Color, LINE_WIDTH, LINK, TEXT_SIZE},
};

/// What all places in a document have in common.
pub struct Shared<'a> {
    pub fonts: &'a Fonts,
    pub is_english: bool,
    /// Why the document cannot be printed, when one of its pictures cannot.
    pub unprintable: RefCell<Option<Unprintable>>,
}

#[derive(Clone, Copy)]
pub struct Context<'a> {
    pub shared: &'a Shared<'a>,
    pub outline: &'a Outline,
    /// The innermost of the groups that decide how fields look.
    pub summary: GroupKind,
    /// Whether the place is in a group of the form's or in a table.
    pub is_in_group: bool,
    pub cell: Option<Cell>,
    /// How wide a line is, in points. Where Typst divides the line by what is in it, this is the least that it can be.
    pub line_width: f64,
    /// The size of the text, in points.
    pub text_size: f64,
    pub is_in_heading: bool,
    pub link_color: Color,
}

/// What a table cell is in.
#[derive(Clone, Copy)]
pub struct Cell {
    pub row: RowKind,
    /// Whether a text or an answer is all there is in the cell.
    pub is_single_text: bool,
}

#[derive(Clone, Copy, PartialEq)]
pub enum RowKind {
    Ordinary,
    Total,
    Header,
}

impl<'a> Context<'a> {
    pub fn new(shared: &'a Shared, outline: &'a Outline) -> Self {
        Self {
            shared,
            outline,
            summary: GroupKind::Plain,
            is_in_group: false,
            cell: None,
            line_width: LINE_WIDTH,
            text_size: TEXT_SIZE,
            is_in_heading: false,
            link_color: LINK,
        }
    }

    pub fn with_width(self, line_width: f64) -> Self {
        Self { line_width, ..self }
    }

    pub fn narrower(self, by: f64) -> Self {
        self.with_width(self.line_width - by)
    }

    pub fn with_size(self, text_size: f64) -> Self {
        Self { text_size, ..self }
    }

    pub fn in_heading(self, size: f64) -> Self {
        Self {
            is_in_heading: true,
            ..self.with_size(size)
        }
    }

    /// What is in a group. Pages and summaries are around what the form has, and are no groups in it.
    pub fn in_group(self, kind: GroupKind) -> Self {
        match kind {
            GroupKind::GridAnswers => self,
            GroupKind::Page | GroupKind::OpenPage => Self {
                is_in_group: false,
                ..self
            },
            GroupKind::CompactSummary | GroupKind::OldSummary | GroupKind::OldSummaryWithoutLines => {
                Self { summary: kind, ..self }
            }
            GroupKind::Box => Self {
                summary: kind,
                is_in_group: true,
                ..self
            },
            _ => Self {
                is_in_group: true,
                ..self
            },
        }
    }

    /// Whether the place is in a heading of a table, which is repeated on the next pages.
    pub fn is_in_header_row(self) -> bool {
        self.cell.is_some_and(|cell| cell.row == RowKind::Header)
    }

    /// The text with characters that can be printed.
    pub fn printable(self, text: &str) -> String {
        self.shared.fonts.characters.printable_text(text)
    }

    /// The alternative text of an image, when it has one that can be printed.
    pub fn alt(self, alt: Option<&str>) -> Option<String> {
        alt.map(|alt| self.printable(alt)).filter(|alt| !alt.is_empty())
    }
}

/// The levels of the headings that have been so far. PDF/UA allows no level to be skipped, so the level of a heading in the
/// PDF comes from the headings that it is under, and the one that the app chose only says which those are.
#[derive(Default)]
pub struct Outline {
    /// How many headings all of these are below, whatever their levels.
    outside: usize,
    levels: RefCell<Vec<usize>>,
}

impl Outline {
    /// For a part that has headings of its own, all of them below those that the part is under.
    pub fn of_part(&self) -> Self {
        Self {
            outside: self.outside + self.levels.borrow().len(),
            levels: RefCell::default(),
        }
    }

    /// The level in the PDF of the next heading.
    pub fn add(&self, level: usize) -> NonZeroUsize {
        /// PDF has no headings below this level.
        const LOWEST: usize = 6;

        let mut levels = self.levels.borrow_mut();
        levels.retain(|&above| above < level);
        let number = self.outside + levels.len();
        levels.push(level);

        NonZeroUsize::MIN.saturating_add(number.min(LOWEST - 1))
    }
}
