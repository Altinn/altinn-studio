//! Shorter ways to create the elements of Typst that the blocks consist of.

use typst::{
    foundations::{Content, Smart, Smart::Custom},
    layout::{BlockBody, BlockElem, Spacing},
    model::ParbreakElem,
    text::{FontWeight, TextElem},
};

use crate::look::{Color, points};

/// What a set rule does in a template: a style for everything in the content that has none of its own.
pub trait Styled: Sized {
    fn weighted(self, weight: FontWeight) -> Self;
    fn colored(self, color: Color) -> Self;
}

impl Styled for Content {
    fn weighted(self, weight: FontWeight) -> Self {
        self.set(TextElem::weight, weight)
    }

    fn colored(self, color: Color) -> Self {
        self.set(TextElem::fill, color.paint())
    }
}

pub fn spacing(gap: f64) -> Smart<Spacing> {
    Custom(points(gap).into())
}

pub fn block(body: Content) -> BlockElem {
    BlockElem::new().with_body(Some(BlockBody::Content(paragraphs(body))))
}

/// Makes paragraphs of the text that is in none. Typst does that itself where there is a paragraph break or a block beside the
/// text. Other text has no element of its own in the PDF, where a screen reader joins it with the text after it.
pub fn paragraphs(body: Content) -> Content {
    Content::sequence([body, ParbreakElem::shared().clone()])
}
