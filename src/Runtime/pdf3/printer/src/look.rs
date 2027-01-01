//! How everything looks, in one place. The values are those that the app itself prints with. Sizes are in points.

use typst::{
    foundations::Smart::Custom,
    layout::{Abs, Em, Length},
    text::FontWeight,
    visualize::{self, Paint, Stroke},
};

pub const TEXT: Color = Color(0x292c30);
pub const SUBTLE_TEXT: Color = Color(0x5b5d60);
pub const LINK: Color = Color(0x005db1);
pub const NOTICE: Color = Color(0xe02e49);
pub const REFERENCE: Color = Color(0xc01b1b);

pub const LINE: Color = Color(0xbbbcbd);

pub const PAGE_MARGIN: f64 = 54.0;
/// What an A4 page has room for between its margins.
pub const LINE_WIDTH: f64 = 595.276 - 2.0 * PAGE_MARGIN;
/// From the text on a page to the footer.
pub const FOOTER_GAP: f64 = PAGE_MARGIN / 2.0;
/// The least that there is from the footer to the edge of the paper. A footer of two lines has a little more.
pub const FOOTER_EDGE: f64 = 8.0;
pub const TEXT_SIZE: f64 = 8.2;
pub const SMALL_SIZE: f64 = 7.4;
/// About 70 characters, since longer lines are hard to read. In parts of the size of the text.
pub const LINE_LENGTH: f64 = 44.0;
/// The space between the capitals of one line and the line above, in parts of the size of the text. With the height of the
/// capitals, there is 1.5 times the size from line to line, and 1.3 times in headings.
pub const LEADING: f64 = 0.77;
pub const HEADING_LEADING: f64 = 0.57;
/// The extra space between letters, which headings do not have. In parts of the size of the text.
pub const TRACKING: f64 = 0.006;

/// What a list takes of the line, with its marks or with numbers of up to two digits.
pub const LIST_INDENT: f64 = 20.0;

pub const GAP_TIGHT: f64 = 6.0;
pub const GAP_BETWEEN: f64 = 17.0;

const HEADING_SIZES: [f64; 6] = [13.0, 11.1, 9.3, 8.3, 8.3, 8.3];

pub fn heading_size(level: usize) -> f64 {
    HEADING_SIZES[level.clamp(1, HEADING_SIZES.len()) - 1]
}

pub const MEDIUM: FontWeight = FontWeight::MEDIUM;
pub const BOLD: FontWeight = FontWeight::BOLD;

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

/// A line of some width.
#[derive(Clone, Copy)]
pub struct Line {
    pub width: f64,
    pub color: Color,
}

impl Line {
    pub const fn solid(width: f64, color: Color) -> Self {
        Self { width, color }
    }

    pub fn stroke(self) -> Stroke {
        Stroke {
            paint: Custom(self.color.paint()),
            thickness: Custom(points(self.width)),
            ..Stroke::default()
        }
    }
}

pub fn points(value: f64) -> Length {
    Abs::pt(value).into()
}

pub fn parts_of_the_size(value: f64) -> Length {
    Em::new(value).into()
}
