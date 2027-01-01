//! What a document consists of. Typst decides where on the pages it goes.

use typst::foundations::Content;

use crate::{
    answers::field,
    document::{Block, BlockKind},
};

pub fn blocks(blocks: &[Block]) -> Content {
    Content::sequence(blocks.iter().map(block_content).collect::<Vec<_>>())
}

fn block_content(block: &Block) -> Content {
    match &block.kind {
        BlockKind::Field(content) => field(content),
    }
}
