//! What is around the content of a PDF: the page, the heading and the footer.

use typst::{
    foundations::{Content, NativeElement, Smart::Custom, Styles},
    layout::{BlockElem, Margin, PageElem, Sides},
    model::{DocumentElem, ListElem, ListMarker, ParElem},
    text::{FontFeatures, Tag, TextElem, TextSize},
};

use crate::{
    Unprintable,
    blocks::{HeadingLook, blocks, heading},
    context::{Context, Outline, Shared},
    document::Document,
    elements::{block, join, spacing},
    fonts::Fonts,
    look::*,
    words::text,
};

/// The whole document, with the page and the text set up.
pub fn document(document: &Document, fonts: &Fonts) -> Result<Content, Unprintable> {
    let shared = Shared {
        fonts,
        is_english: document.language == "en",
    };
    let outline = Outline::default();
    let at = Context::new(&shared, &outline);

    let content = join([
        document
            .owner
            .as_ref()
            .map(|owner| block(text(owner, at)).with_below(spacing(GAP_TIGHT)).pack()),
        document.heading.as_ref().map(|name| {
            let name = text(name, at.in_heading(heading_size(1)));
            // The owner's name is a part of the heading
            let look = HeadingLook {
                above: GAP_TIGHT,
                ..HeadingLook::default()
            };

            heading(1, name, look, at)
        }),
        Some(blocks(&document.blocks, at)),
    ]);

    let mut styles = page_styles();
    styles.set(
        DocumentElem::title,
        Some(TextElem::packed(at.printable(&document.name))),
    );
    styles.set(TextElem::font, fonts.families());
    styles.set(TextElem::lang, document.language.parse()?);
    styles.set(TextElem::region, Some("NO".parse()?));

    Ok(content.styled_with_map(styles))
}

fn page_styles() -> Styles {
    let mut styles = Styles::new();
    let margin = Sides::splat(Some(Custom(points(PAGE_MARGIN).into())));
    styles.set(
        PageElem::margin,
        Custom(Margin {
            sides: margin,
            two_sided: None,
        }),
    );
    styles.set(TextElem::size, TextSize(points(TEXT_SIZE)));
    styles.set(TextElem::fill, TEXT.paint());
    styles.set(BlockElem::above, spacing(GAP_BETWEEN));
    styles.set(BlockElem::below, spacing(GAP_BETWEEN));
    styles.set(TextElem::tracking, parts_of_the_size(TRACKING));
    styles.set(ParElem::leading, parts_of_the_size(LEADING));
    styles.set(ParElem::spacing, parts_of_the_size(LEADING));
    styles.set(ListElem::body_indent, points(7.0));
    styles.set(
        ListElem::marker,
        ListMarker::Content(["•", "◦", "▪"].map(TextElem::packed).into()),
    );
    // The font would otherwise draw "12x34" and "->" as "12×34" and "→", and "l" and "I" as the same line
    let features = [(Tag::from_bytes(b"calt"), 0), (Tag::from_bytes(b"cv05"), 1)];
    styles.set(TextElem::features, FontFeatures(features.into_iter().collect()));

    styles
}
