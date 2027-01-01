//! How everything looks, in one place. The values are those that the app itself prints with. Sizes are in points.

use typst::{
    layout::{Abs, Em, Length},
    text::FontWeight,
    visualize::{self, Paint},
};

pub const TEXT: Color = Color(0x292c30);
pub const SUBTLE_TEXT: Color = Color(0x5b5d60);

pub const PAGE_MARGIN: f64 = 54.0;
/// What an A4 page has room for between its margins.
pub const LINE_WIDTH: f64 = 595.276 - 2.0 * PAGE_MARGIN;
pub const TEXT_SIZE: f64 = 8.2;
/// The space between the capitals of one line and the line above, in parts of the size of the text. With the height of the
/// capitals, there is 1.5 times the size from line to line, and 1.3 times in headings.
pub const LEADING: f64 = 0.77;
pub const HEADING_LEADING: f64 = 0.57;
/// The extra space between letters, which headings do not have. In parts of the size of the text.
pub const TRACKING: f64 = 0.006;

pub const GAP_TIGHT: f64 = 6.0;
pub const GAP_BETWEEN: f64 = 17.0;

const HEADING_SIZES: [f64; 6] = [13.0, 11.1, 9.3, 8.3, 8.3, 8.3];

pub fn heading_size(level: usize) -> f64 {
    HEADING_SIZES[level.clamp(1, HEADING_SIZES.len()) - 1]
}

pub const MEDIUM: FontWeight = FontWeight::MEDIUM;

/// A color as red, green and blue.
#[derive(Clone, Copy)]
pub struct Color(u32);

impl Color {
    pub fn paint(self) -> Paint {
        Paint::Solid(self.color())
    }

    fn color(self) -> visualize::Color {
        let [_, red, green, blue] = self.0.to_be_bytes();

        visualize::Color::from_u8(red, green, blue, u8::MAX)
    }
}

pub fn points(value: f64) -> Length {
    Abs::pt(value).into()
}

pub fn parts_of_the_size(value: f64) -> Length {
    Em::new(value).into()
}
