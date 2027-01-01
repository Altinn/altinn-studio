//! How everything looks, in one place. The values are those that the app itself prints with. Sizes are in points.

use std::sync::Arc;

use typst::{
    foundations::Smart::Custom,
    layout::{Abs, Em, Length},
    text::FontWeight,
    visualize::{self, DashLength, Paint, Stroke},
};

use crate::{
    context::{Cell, RowKind},
    document::{FieldKind, GroupKind, LabelPlacement, LogoSize, NoticeKind, TableKind},
};

pub const TEXT: Color = Color(0x292c30);
pub const SUBTLE_TEXT: Color = Color(0x5b5d60);
pub const TABLE_TEXT: Color = Color(0x002c54);
pub const LINK: Color = Color(0x005db1);
pub const NOTICE: Color = Color(0xe02e49);
pub const REFERENCE: Color = Color(0xc01b1b);

pub const LINE: Color = Color(0xbbbcbd);
pub const STRONG_LINE: Color = Color(0x5b5d60);
pub const TABLE_LINE: Color = Color(0x99c0e3);
pub const SUMMARY_LINE: Color = Color(0x008fd6);
pub const INDENT_LINE: Color = Color(0x949494);
pub const BOX_LINE: Color = Color(0xefefef);

pub const PIN: Color = Color(0x2a81cb);
pub const SHAPE: Color = Color(0x3388ff);
/// Where the map has no picture, such as abroad.
pub const NO_MAP: Color = Color(0xdddddd);
pub const PAPER: Color = Color(0xffffff);

pub const GRAY_FILL: Color = Color(0xf3f3f4);
pub const PAGE_FILL: Color = Color(0xddeaf6);

pub const PAGE_MARGIN: f64 = 54.0;
/// What an A4 page has room for between its margins.
pub const LINE_WIDTH: f64 = 595.276 - 2.0 * PAGE_MARGIN;
/// From the text on a page to the footer.
pub const FOOTER_GAP: f64 = PAGE_MARGIN / 2.0;
/// The least that there is from the footer to the edge of the paper. A footer of two lines has a little more.
pub const FOOTER_EDGE: f64 = 8.0;
pub const TEXT_SIZE: f64 = 8.2;
pub const SMALL_SIZE: f64 = 7.4;
pub const RADIUS: f64 = 2.0;
/// Browsers print 96 pixels to the inch.
pub const PIXEL: f64 = 0.75;
/// The most pixels that a picture the user has uploaded is wide.
pub const PICTURE_WIDTH: f64 = 150.0;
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
pub const GAP_WITHIN: f64 = 9.7;
pub const GAP_BETWEEN: f64 = 17.0;
pub const GAP_LOGO: f64 = 25.0;

/// The level that a title looks like when the app does not say.
pub const STANDARD_LEVEL: usize = 4;

const HEADING_SIZES: [f64; 6] = [13.0, 11.1, 9.3, 8.3, 8.3, 8.3];

pub fn heading_size(level: usize) -> f64 {
    HEADING_SIZES[level.clamp(1, HEADING_SIZES.len()) - 1]
}

pub fn logo_height(size: LogoSize) -> f64 {
    match size {
        LogoSize::Small => 24.0,
        LogoSize::Medium => 42.0,
        LogoSize::Large => 78.0,
    }
}

pub const REGULAR: FontWeight = FontWeight::REGULAR;
pub const MEDIUM: FontWeight = FontWeight::MEDIUM;
pub const SEMIBOLD: FontWeight = FontWeight::SEMIBOLD;
pub const BOLD: FontWeight = FontWeight::BOLD;

pub fn group_title_weight(kind: GroupKind) -> FontWeight {
    match kind {
        GroupKind::Accordion => BOLD,
        GroupKind::Page => REGULAR,
        GroupKind::AboutTheInstance => SEMIBOLD,
        _ => MEDIUM,
    }
}

/// How far the content of a group is from each of the sides where the group has a line or a fill.
pub fn group_inset(kind: GroupKind) -> f64 {
    match kind {
        GroupKind::Outlined => 8.0,
        GroupKind::Panel => 11.0,
        GroupKind::Indented | GroupKind::Box | GroupKind::Accordion => 9.0,
        GroupKind::Page => 6.0,
        _ => 0.0,
    }
}

/// How a field looks when its answer is text.
pub struct FieldLook {
    /// That of a label above or beside the answer. One on the same line looks like the text around it.
    pub label_weight: FontWeight,
    /// None is that of the text around it.
    pub answer_weight: Option<FontWeight>,
    pub label_placement: Option<LabelPlacement>,
    pub has_line_below: bool,
    /// Whether an answer of several texts is a list, and not only lines.
    pub has_bullets: bool,
}

/// What the older Summary has around its fields.
fn is_old_summary(summary: GroupKind) -> bool {
    matches!(summary, GroupKind::OldSummary | GroupKind::OldSummaryWithoutLines)
}

pub fn field(kind: FieldKind, summary: GroupKind, cell: Option<Cell>) -> FieldLook {
    let (label_weight, answer_weight) = match cell.map(|cell| cell.row) {
        None if is_old_summary(summary) || !matches!(kind, FieldKind::Asked) => (SEMIBOLD, Some(REGULAR)),
        None => (REGULAR, Some(MEDIUM)),
        Some(RowKind::Total) => (SEMIBOLD, Some(MEDIUM)),
        // Answers in a heading stand out as much as the rest of it
        Some(RowKind::Ordinary | RowKind::Header) => (SEMIBOLD, None),
    };
    let label_placement = match (summary, kind) {
        // The label of a table of files is above the table in a compact summary, too
        (GroupKind::CompactSummary, FieldKind::Upload) => None,
        (GroupKind::CompactSummary | GroupKind::Box, _) => Some(LabelPlacement::SameLine),
        _ => None,
    };

    FieldLook {
        label_weight,
        answer_weight,
        label_placement,
        has_line_below: summary == GroupKind::OldSummary && cell.is_none(),
        has_bullets: !is_old_summary(summary),
    }
}

/// A color as red, green and blue.
#[derive(Clone, Copy)]
pub struct Color(u32);

impl Color {
    pub fn paint(self) -> Paint {
        Paint::Solid(self.color())
    }

    /// The color as seen through, where 1 is not at all.
    pub fn thin_paint(self, opacity: f64) -> Paint {
        let [_, red, green, blue] = self.0.to_be_bytes();

        Paint::Solid(visualize::Color::from_u8(red, green, blue, (opacity * 255.0) as u8))
    }

    pub fn hex(self) -> String {
        format!("#{:06x}", self.0)
    }

    fn color(self) -> visualize::Color {
        let [_, red, green, blue] = self.0.to_be_bytes();

        visualize::Color::from_u8(red, green, blue, u8::MAX)
    }
}

/// A line of some width, which can be dashed or dotted.
#[derive(Clone, Copy)]
pub struct Line {
    pub width: f64,
    pub color: Color,
    pub dash: Dash,
}

#[derive(Clone, Copy)]
pub enum Dash {
    None,
    Dashed,
    Dotted,
}

impl Line {
    pub const fn solid(width: f64, color: Color) -> Self {
        let dash = Dash::None;

        Self { width, color, dash }
    }

    pub const fn dashed(color: Color) -> Self {
        let (width, dash) = (0.75, Dash::Dashed);

        Self { width, color, dash }
    }

    pub fn stroke(self) -> Stroke {
        let dash = match self.dash {
            Dash::None => None,
            Dash::Dashed => Some(vec![DashLength::Length(points(2.2)), DashLength::Length(points(1.6))]),
            Dash::Dotted => Some(vec![DashLength::LineWidth, DashLength::Length(points(2.0))]),
        };

        // Typst mixes the line under the last row on a page with the one that ends the table, unless all of it is set
        Stroke {
            paint: Custom(self.color.paint()),
            thickness: Custom(points(self.width)),
            dash: Custom(dash.map(Into::into)),
            ..Stroke::default()
        }
    }

    pub fn shared_stroke(self) -> Arc<Stroke> {
        Arc::new(self.stroke())
    }
}

pub fn points(value: f64) -> Length {
    Abs::pt(value).into()
}

pub fn parts_of_the_size(value: f64) -> Length {
    Em::new(value).into()
}

pub struct Severity {
    pub fill: Color,
    pub line: Color,
    pub text: Color,
    pub icon: &'static str,
    pub filled_icon: &'static str,
    pub icon_color: Color,
    pub filled_icon_color: Color,
}

pub fn severity(name: &str) -> Severity {
    match name {
        "success" => Severity {
            fill: Color(0xdaeddd),
            line: Color(0x108c22),
            text: Color(0x023409),
            icon: include_str!("../icons/CheckmarkCircle.svg"),
            filled_icon: include_str!("../icons/CheckmarkCircleFill.svg"),
            icon_color: Color(0x068718),
            filled_icon_color: Color(0x056d13),
        },
        "warning" => Severity {
            fill: Color(0xfae6c6),
            line: Color(0xa56d13),
            text: Color(0x3c2807),
            icon: include_str!("../icons/ExclamationmarkTriangle.svg"),
            filled_icon: include_str!("../icons/ExclamationmarkTriangleFill.svg"),
            icon_color: Color(0xa56d13),
            filled_icon_color: Color(0x80540f),
        },
        // An Alert and a Panel have different names for it
        "danger" | "error" => Severity {
            fill: Color(0xf8e4e4),
            line: Color(0xce4d4d),
            text: Color(0x590d0d),
            icon: include_str!("../icons/XMarkOctagon.svg"),
            filled_icon: include_str!("../icons/XMarkOctagonFill.svg"),
            icon_color: Color(0xc01b1b),
            filled_icon_color: Color(0xb81a1a),
        },
        _ => Severity {
            fill: Color(0xdcebf6),
            line: Color(0x1f7dc5),
            text: Color(0x042d4d),
            icon: include_str!("../icons/InformationSquare.svg"),
            filled_icon: include_str!("../icons/InformationSquareFill.svg"),
            icon_color: Color(0x0860a3),
            filled_icon_color: Color(0x0860a3),
        },
    }
}

/// The box beside a choice, and the character that says the same to a screen reader when the app sends no text for it.
pub fn choice_box(is_single: bool, is_chosen: bool) -> (&'static str, &'static str) {
    match (is_single, is_chosen) {
        (true, true) => (include_str!("../icons/RadioChecked.svg"), "◉"),
        (true, false) => (include_str!("../icons/RadioEmpty.svg"), "○"),
        (false, true) => (include_str!("../icons/CheckboxChecked.svg"), "☑"),
        (false, false) => (include_str!("../icons/CheckboxEmpty.svg"), "☐"),
    }
}

pub const PIN_ICON: &str = include_str!("../icons/LocationPin.svg");
pub const FILE_ICON: &str = include_str!("../icons/File.svg");

pub fn file_icon(name: &str) -> &'static str {
    let extension = name.rsplit('.').next().unwrap_or_default().to_lowercase();

    match extension.as_str() {
        "pdf" => include_str!("../icons/FilePdf.svg"),
        "doc" | "docx" => include_str!("../icons/FileWord.svg"),
        "xls" | "xlsx" => include_str!("../icons/FileExcel.svg"),
        "csv" => include_str!("../icons/FileCsv.svg"),
        _ => FILE_ICON,
    }
}

pub struct NoticeLook {
    pub title_size: f64,
    pub icon_size: f64,
    pub is_alert: bool,
}

/// A Panel in a group has a smaller icon.
pub fn notice(kind: NoticeKind, is_in_group: bool) -> NoticeLook {
    match kind {
        NoticeKind::Alert => NoticeLook {
            title_size: heading_size(3),
            icon_size: 11.0,
            is_alert: true,
        },
        NoticeKind::Panel => NoticeLook {
            title_size: heading_size(2),
            icon_size: if is_in_group { 14.7 } else { 22.0 },
            is_alert: false,
        },
    }
}

pub struct TableLook {
    pub title_size: f64,
    pub title_weight: FontWeight,
    pub title_color: Color,
    pub text_color: Color,
    pub inset_x: f64,
    pub header: RowLook,
    pub row: RowLook,
}

#[derive(Clone, Copy)]
pub struct RowLook {
    pub size: f64,
    pub weight: FontWeight,
    pub line: Option<Line>,
    pub fill: Option<Color>,
    pub inset_y: f64,
    /// Whether a cell that is lower than the others has its content in the middle, and not at the top.
    pub is_centered: bool,
}

/// The app means to make its tables alike (TODO 1779 in BaseTable.module.css), which would leave only the standard one.
pub fn table(kind: TableKind) -> TableLook {
    let header = RowLook {
        size: TEXT_SIZE,
        weight: SEMIBOLD,
        line: Some(Line::solid(1.5, TABLE_LINE)),
        fill: None,
        inset_y: 7.5,
        is_centered: true,
    };
    let row = RowLook {
        weight: REGULAR,
        line: Some(Line::solid(0.75, TABLE_LINE)),
        ..header
    };
    let standard = TableLook {
        title_size: 10.4,
        title_weight: SEMIBOLD,
        title_color: TABLE_TEXT,
        text_color: TABLE_TEXT,
        inset_x: 5.0,
        header,
        row,
    };
    let subform_line = Some(Line::solid(0.75, Color(0xdde3e5)));

    match kind {
        TableKind::Standard => standard,
        TableKind::RepeatingGroup => TableLook {
            header: RowLook {
                line: row.line,
                ..header
            },
            row: RowLook {
                is_centered: false,
                ..row
            },
            ..standard
        },
        TableKind::Grid => TableLook {
            title_size: heading_size(4),
            title_weight: MEDIUM,
            header: RowLook {
                weight: MEDIUM,
                line: Some(Line::solid(1.5, TEXT)),
                ..header
            },
            row: RowLook {
                line: Some(Line::dashed(STRONG_LINE)),
                ..row
            },
            ..standard
        },
        TableKind::Subform => TableLook {
            header: RowLook {
                line: subform_line,
                fill: Some(Color(0xf5f5f5)),
                inset_y: 14.0,
                ..header
            },
            row: RowLook {
                line: subform_line,
                inset_y: 12.5,
                ..row
            },
            ..standard
        },
        TableKind::Files => TableLook {
            title_size: TEXT_SIZE,
            title_color: TEXT,
            text_color: TEXT,
            inset_x: 4.0,
            header: RowLook {
                size: 6.5,
                weight: BOLD,
                line: None,
                inset_y: 3.0,
                ..header
            },
            row: RowLook {
                size: SMALL_SIZE,
                line: Some(Line {
                    width: 0.75,
                    color: STRONG_LINE,
                    dash: Dash::Dotted,
                }),
                inset_y: 6.0,
                ..row
            },
            ..standard
        },
        TableKind::Signing => TableLook {
            title_size: heading_size(3),
            title_weight: MEDIUM,
            title_color: TEXT,
            header: RowLook {
                weight: REGULAR,
                line: Some(Line::solid(1.5, Color(0x004f96))),
                ..header
            },
            ..standard
        },
    }
}
