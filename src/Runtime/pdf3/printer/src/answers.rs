//! Fields: what the user has been asked for, and what they have answered.

use typst::foundations::{Content, NativeElement};

use crate::{
    document::{Answer, Field},
    elements::{Styled, block},
    look::{MEDIUM, SUBTLE_TEXT},
    words::lines,
};

pub fn field(field: &Field) -> Content {
    block(answer_text(&field.answer)).pack()
}

fn answer_text(answer: &Answer) -> Content {
    match answer {
        Answer::None { content } => lines(content).emph().colored(SUBTLE_TEXT),
        Answer::Value { content } => lines(content).weighted(MEDIUM),
    }
}
