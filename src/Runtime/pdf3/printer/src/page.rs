//! What is around the content of a PDF: the page, the logo, the heading and the footer.

use typst::{
    comemo::Tracked,
    diag::SourceResult,
    engine::Engine,
    foundations::{
        Args, Content, Context as Place, ContextElem, Dict, IntoValue, NativeElement, NativeFunc, Smart, Smart::Custom,
        Styles, Value, func,
    },
    introspection::{Counter, CounterKey},
    layout::{Alignment, BlockElem, BoxElem, Celled, HElem, Length, Margin, PageElem, Sides, Sizing, measure},
    model::{DocumentElem, ListElem, ListMarker, NumberingPattern, ParElem},
    syntax::Span,
    text::{FontFeatures, Tag, TextElem, TextSize},
    visualize::ImageFit,
};

use crate::{
    Unprintable,
    blocks::{HeadingLook, blocks, heading},
    context::{Context, Outline, Shared},
    document::{Document, Footer, Logo},
    elements::{Styled, block, border, centered_columns, columns, inset, join, share, spacing},
    fonts::Fonts,
    images::shown_image,
    look::*,
    words::text,
};

/// The whole document, with the page and the text set up.
pub fn document(document: &Document, fonts: &Fonts) -> Result<Content, Unprintable> {
    let shared = Shared {
        fonts,
        is_english: document.language == "en",
        unprintable: None.into(),
    };
    let outline = Outline::default();
    let at = Context::new(&shared, &outline);

    let mut content = join([
        document.logo.as_ref().map(|picture| logo(picture, at)),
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
    if let Some(reason) = shared.unprintable.take() {
        return Err(reason);
    }

    let mut styles = page_styles();
    if let Some(about) = &document.footer {
        /// As wide as the number of any page in the document.
        const WIDEST_NUMBER: &str = "0000 / 0000";

        content = with_room_for_footer(content, footer(about, TextElem::packed(WIDEST_NUMBER), at));
        let number = ContextElem::new(page_number::func()).pack();
        styles.set(PageElem::footer, Custom(Some(footer(about, number, at))));
    }
    styles.set(
        DocumentElem::title,
        Some(TextElem::packed(at.printable(&document.name))),
    );
    styles.set(TextElem::font, fonts.families());
    styles.set(TextElem::lang, document.language.parse()?);
    styles.set(TextElem::region, Some("NO".parse()?));

    // The footers only have the styles that count as set for the whole document
    Ok(content.styled_with_map(styles.liftable()))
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
    styles.set(PageElem::footer_descent, points(FOOTER_GAP).into());
    styles.set(PageElem::footer, Custom(None));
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

fn logo(logo: &Logo, at: Context) -> Content {
    let image = shown_image("The logo", &logo.data, logo.alt.as_deref(), at, |image, _| {
        // A wide logo is smaller, instead of without its ends
        image
            .with_height(points(logo_height(logo.size)).into())
            .with_fit(ImageFit::Contain)
    });
    let half = at.with_width((at.line_width - GAP_WITHIN) / 2.0);
    let owner = logo.owner.as_ref().map(|owner| text(owner, half));

    block(centered_columns(image.into_iter().chain(owner), GAP_WITHIN))
        .with_below(spacing(GAP_LOGO))
        .pack()
}

fn footer(footer: &Footer, page_number: Content, at: Context) -> Content {
    // The reference and the page number take less than half of the line
    let at = at.with_width(at.line_width / 2.0);
    let notice = footer
        .notice
        .as_ref()
        .map(|notice| text(notice, at).emph().colored(NOTICE));
    let title = footer.title.as_ref().map(|title| text(title, at));
    let reference = footer.reference.as_ref().map(|reference| {
        let generated = footer.generated.as_deref().unwrap_or_default();
        let reference = text(&format!("{generated} ID:{reference}"), at)
            .colored(REFERENCE)
            .weighted(BOLD);
        let framed = BoxElem::new()
            .with_inset(inset(6.0, 4.0))
            .with_stroke(border(Line::solid(0.75, REFERENCE)))
            .with_body(Some(reference));

        Content::sequence([framed.pack(), HElem::new(points(9.0).into()).pack()])
    });
    // A preview says that it is one, and has no page numbers
    let page_number = footer.notice.is_none().then_some(page_number);

    columns(
        [share(1.0), Sizing::Auto],
        0.0,
        [join([notice, title]), join([reference, page_number])],
    )
    .with_align(Celled::Value(Custom(Alignment::HORIZON)))
    .pack()
}

/// The number of the page and how many there are.
#[func(contextual)]
fn page_number(engine: &mut Engine, context: Tracked<Place>, span: Span) -> SourceResult<Value> {
    let pattern: NumberingPattern = "1 / 1".parse().expect("it is a pattern");

    Counter::new(CounterKey::Page).display(engine, context, span, Custom(pattern.into()), Smart::Auto, true)
}

/// The pages of the document, where the margin at the bottom is larger when the footer needs that.
fn with_room_for_footer(body: Content, footer: Content) -> Content {
    let values = [body, footer].map(IntoValue::into_value);
    let func = in_margin_for_footer::func().with(&mut Args::new(Span::detached(), values));

    ContextElem::new(func).pack()
}

#[func(contextual)]
fn in_margin_for_footer(
    engine: &mut Engine,
    context: Tracked<Place>,
    span: Span,
    body: Content,
    footer: Content,
) -> SourceResult<Content> {
    let size = measure(engine, context, span, Custom(points(LINE_WIDTH)), Smart::Auto, footer)?;
    let margin = FOOTER_GAP + height(&size) + FOOTER_EDGE;
    let sides = Sides {
        bottom: Some(Custom(points(margin.max(PAGE_MARGIN)).into())),
        ..Sides::default()
    };

    Ok(body.set(PageElem::margin, Custom(Margin { sides, two_sided: None })))
}

fn height(size: &Dict) -> f64 {
    let height = size
        .get("height")
        .ok()
        .and_then(|height| height.clone().cast::<Length>().ok());

    height.expect("Typst says how large it is").abs.to_pt()
}
