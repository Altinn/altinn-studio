//! What a PDF says, as the app's backend sends it. The types are described in its `PdfDocument.cs`.
//!
//! What has the value that it has when nobody sets it is not sent.
//!
//! The tests refuse a field that nothing here reads. A PDF would be without it, and nothing would say so.

use serde::Deserialize;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Document {
    pub language: String,
    pub name: String,
    pub blocks: Vec<Block>,
}

#[derive(Deserialize)]
pub struct Block {
    #[serde(flatten)]
    pub kind: BlockKind,
}

#[derive(Deserialize)]
#[serde(tag = "type", rename_all = "camelCase", rename_all_fields = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub enum BlockKind {
    Field(Field),
}

#[derive(Deserialize)]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub struct Field {
    pub answer: Answer,
}

#[derive(Deserialize)]
#[serde(tag = "type", rename_all = "camelCase", rename_all_fields = "camelCase")]
#[cfg_attr(test, serde(deny_unknown_fields))]
pub enum Answer {
    Value { content: String },
    None { content: String },
}
