//! What a document consists of. Typst decides where on the pages it goes.

use typst::foundations::Content;

use crate::{
    answers::field,
    context::Context,
    document::{Block, BlockKind},
};

pub fn blocks(blocks: &[Block], at: Context) -> Content {
    Content::sequence(blocks.iter().map(|block| block_content(block, at)).collect::<Vec<_>>())
}

fn block_content(block: &Block, at: Context) -> Content {
    match &block.kind {
        BlockKind::Field(content) => field(content, at),
    }
}
