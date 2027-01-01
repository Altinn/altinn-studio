//! Fields: what the user has been asked for, and what they have answered.

use typst::foundations::{Content, NativeElement};

use crate::{
    context::Context,
    document::{Answer, Field},
    elements::{Styled, block},
    look::{MEDIUM, SUBTLE_TEXT},
    words::lines,
};

pub fn field(field: &Field, at: Context) -> Content {
    block(answer_text(&field.answer, at)).pack()
}

fn answer_text(answer: &Answer, at: Context) -> Content {
    match answer {
        Answer::None { content } => lines(content, at).emph().colored(SUBTLE_TEXT),
        Answer::Value { content } => lines(content, at).weighted(MEDIUM),
    }
}
