//! Plain text.

use typst::{
    foundations::Content,
    model::ParbreakElem,
    text::{LinebreakElem, TextElem},
};

/// Text without formatting, whatever it looks like.
pub fn text(text: &str) -> Content {
    TextElem::packed(text)
}

/// Plain text that can have several lines, as answers can.
pub fn lines(content: &str) -> Content {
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
        lines.push(text(line));
    }

    Content::sequence(lines)
}
