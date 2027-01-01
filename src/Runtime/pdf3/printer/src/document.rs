//! What a PDF says, as the app's backend sends it. The types are described in its `PdfDocument.cs`.
//!
//! What has the value that it has when nobody sets it is not sent. What is added here must be optional. The README says why,
//! under "Changes to what apps send".
//!
//! The tests refuse a field that nothing here reads. A PDF would be without it, and nothing would say so.

use base64::{Engine, prelude::BASE64_STANDARD};
use serde::{Deserialize, Deserializer, de::Error};
use typst::foundations::Bytes;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Document {
    pub language: String,
    pub name: String,
    pub heading: Option<String>,
    pub owner: Option<String>,
    pub logo: Option<Logo>,
    pub footer: Option<Footer>,
    pub blocks: Vec<Block>,
}

/// An image file.
pub struct File(pub Bytes);

impl<'de> Deserialize<'de> for File {
    fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        let base64 = String::deserialize(deserializer)?;

        BASE64_STANDARD
            .decode(base64)
            .map(|data| Self(Bytes::new(data)))
            .map_err(D::Error::custom)
    }
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Logo {
    pub data: File,
    pub alt: Option<String>,
    #[serde(default)]
    pub size: LogoSize,
    pub owner: Option<String>,
}

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum LogoSize {
    #[default]
    Small,
    Medium,
    Large,
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Footer {
    pub notice: Option<String>,
    pub title: Option<String>,
    pub generated: Option<String>,
    pub reference: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Block {
    /// The columns the block spans, of twelve. A block without a width has a line of its own.
    pub width: Option<usize>,
    #[serde(default)]
    pub break_before: bool,
    #[serde(default)]
    pub break_after: bool,
    #[serde(flatten)]
    pub kind: BlockKind,
}

#[derive(Deserialize)]
#[serde(tag = "type", rename_all = "camelCase", rename_all_fields = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub enum BlockKind {
    Heading {
        level: usize,
        content: String,
    },
    Text {
        content: String,
    },
    Html {
        content: String,
    },
    Link {
        content: String,
        address: String,
    },
    // With braces, since serde lets a variant without them have any field
    Divider {},
    Notice(Notice),
    Field(Field),
    Attachment {
        name: String,
        #[serde(default)]
        is_link: bool,
    },
    Signature {
        signer: String,
        time: String,
    },
    Facts {
        items: Vec<Fact>,
        #[serde(default)]
        has_strong_values: bool,
    },
    Group(Group),
    Rows(Rows),
    Table(Table),
    Image(Image),
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Notice {
    #[serde(default)]
    pub kind: NoticeKind,
    pub severity: String,
    pub title: Option<String>,
    pub content: Option<String>,
    #[serde(default)]
    pub has_no_icon: bool,
    pub icon_alt: Option<String>,
}

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum NoticeKind {
    #[default]
    Panel,
    Alert,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Field {
    pub label: Option<String>,
    pub description: Option<String>,
    pub answer: Answer,
    #[serde(default)]
    pub kind: FieldKind,
    pub label_placement: Option<LabelPlacement>,
}

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum FieldKind {
    #[default]
    Asked,
    Given,
    Upload,
}

#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum LabelPlacement {
    SameLine,
    Beside,
}

#[derive(Deserialize)]
#[serde(tag = "type", rename_all = "camelCase", rename_all_fields = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub enum Answer {
    Value { content: String },
    Label { content: String },
    None { content: String },
    List { items: Vec<String> },
    Choices(Choices),
    Transfer(FileTransfer),
    Picture { data: File, alt: Option<String> },
    Map(Map),
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Choices {
    pub items: Vec<Choice>,
    #[serde(default)]
    pub is_single: bool,
    #[serde(default)]
    pub is_row: bool,
    pub chosen_alt: Option<String>,
    pub not_chosen_alt: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Choice {
    pub content: String,
    #[serde(default)]
    pub is_chosen: bool,
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct FileTransfer {
    pub name: String,
    pub id: String,
    pub status: String,
    pub severity: String,
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Map {
    pub width: f64,
    pub height: f64,
    pub tiles: Vec<Tile>,
    #[serde(default)]
    pub shapes: Vec<Shape>,
    #[serde(default)]
    pub markers: Vec<Point>,
    #[serde(default)]
    pub labels: Vec<MapLabel>,
    pub location: Option<String>,
    pub attribution: String,
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Tile {
    pub data: File,
    #[serde(default)]
    pub x: f64,
    #[serde(default)]
    pub y: f64,
}

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(default)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Point {
    pub x: f64,
    pub y: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Shape {
    pub lines: Vec<Vec<Point>>,
    #[serde(default)]
    pub is_area: bool,
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct MapLabel {
    pub content: String,
    #[serde(default)]
    pub place: Point,
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Fact {
    pub name: String,
    pub value: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Group {
    pub blocks: Vec<Block>,
    #[serde(default)]
    pub kind: GroupKind,
    pub title: Option<String>,
    pub title_level: Option<usize>,
    pub description: Option<String>,
}

#[derive(Clone, Copy, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum GroupKind {
    #[default]
    Plain,
    Outlined,
    Panel,
    Indented,
    Accordion,
    Accordions,
    Page,
    OpenPage,
    AboutTheInstance,
    CompactSummary,
    OldSummary,
    OldSummaryWithoutLines,
    Box,
    GridAnswers,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Rows {
    pub items: Vec<Vec<Block>>,
    pub title: Option<String>,
    pub description: Option<String>,
    #[serde(default)]
    pub is_nested: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Table {
    #[serde(default)]
    pub kind: TableKind,
    pub rows: Vec<Row>,
    pub title: Option<String>,
    pub description: Option<String>,
    #[serde(default)]
    pub widths: Vec<Option<f64>>,
}

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum TableKind {
    #[default]
    Standard,
    RepeatingGroup,
    Grid,
    Subform,
    Files,
    Signing,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Row {
    pub cells: Vec<Cell>,
    #[serde(default)]
    pub is_header: bool,
    #[serde(default)]
    pub is_total: bool,
    #[serde(default)]
    pub is_read_only: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Cell {
    pub blocks: Vec<Block>,
    pub description: Option<String>,
    pub column_span: Option<usize>,
    #[serde(default)]
    pub align: Alignment,
}

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Alignment {
    #[default]
    Start,
    Center,
    End,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Image {
    pub data: Option<File>,
    pub alt: Option<String>,
    pub scale: Option<f64>,
    pub max_width: Option<f64>,
    #[serde(default)]
    pub align: Alignment,
}
