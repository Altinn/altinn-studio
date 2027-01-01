//! Has Typst lay out content on pages, and makes a PDF of them.

use typst::{
    World,
    comemo::{Constraint, Track},
    diag::{SourceDiagnostic, SourceResult},
    engine::{Engine, Route, Sink, Traced},
    foundations::{Content, Datetime, Output, StyleChain, Target, TargetElem},
    introspection::{EmptyIntrospector, Introspector},
    utils::Protected,
};
use typst_layout::{PagedDocument, layout_document};
use typst_pdf::{PdfOptions, PdfStandard, PdfStandards, Timestamp};

use crate::fonts::Fonts;

/// The PDF, or why Typst refuses to make it.
pub fn make_pdf(content: &Content, fonts: &Fonts) -> Result<Vec<u8>, String> {
    let options = PdfOptions {
        standards: PdfStandards::new(&[PdfStandard::A_2a, PdfStandard::Ua_1])
            .map_err(|error| error.message().to_string())?,
        timestamp: now().map(Timestamp::new_utc),
        ..PdfOptions::default()
    };

    lay_out(content, fonts)
        .and_then(|pages| typst_pdf::pdf(&pages, &options))
        .map_err(|errors| describe(&errors))
}

/// The same as Typst does with a file in its own language, after it has read that. It would count the content as a part of
/// the library, and read all of it once more to see whether the library is the same.
pub fn lay_out(content: &Content, fonts: &Fonts) -> SourceResult<PagedDocument> {
    /// As many as Typst has.
    const MOST_ATTEMPTS: usize = 5;

    let library = fonts.library();
    let world: &dyn World = fonts;
    let traced = Traced::default();
    let target = TargetElem::target.set(Target::Paged).wrap();
    let base = StyleChain::new(&library.styles);
    let styles = base.chain(&target);

    // The footers have the number of pages, which there is only when there has been a layout
    let mut before: Option<PagedDocument> = None;
    let mut attempts = 0;
    loop {
        let introspector = before
            .as_ref()
            .map_or(&EmptyIntrospector as &dyn Introspector, Output::introspector);
        let constraint = Constraint::new();
        let mut sink = Sink::new();
        let mut engine = Engine {
            world: world.track(),
            library,
            introspector: Protected::new(introspector.track_with(&constraint)),
            traced: traced.track(),
            sink: sink.track_mut(),
            route: Route::default(),
        };
        let document = layout_document(&mut engine, content, styles)?;
        attempts += 1;
        if attempts == MOST_ATTEMPTS || constraint.validate(Output::introspector(&document)) {
            let errors = sink.delayed();

            return if errors.is_empty() { Ok(document) } else { Err(errors) };
        }
        before = Some(document);
    }
}

fn now() -> Option<Datetime> {
    let now = time::OffsetDateTime::now_utc();

    Datetime::from_ymd_hms(
        now.year(),
        now.month().into(),
        now.day(),
        now.hour(),
        now.minute(),
        now.second(),
    )
}

/// Why Typst refuses a document. The app logs it, and Typst's own words can have what a user has written or the name of a
/// file in them, so only those that are known not to are used.
fn describe(errors: &[SourceDiagnostic]) -> String {
    const REASONS: [&str; 11] = [
        "maximum show rule depth exceeded",
        "maximum layout depth exceeded",
        "failed to load linked image",
        "failed to parse SVG",
        "missing a CMYK profile",
        "missing alt text",
        "could not be displayed with",
        "disallowed codepoint",
        "Unicode private area",
        "cannot combine underline, overline, or strike",
        "heading",
    ];

    let mut reasons: Vec<_> = errors
        .iter()
        .map(|error| {
            let reason = REASONS.into_iter().find(|reason| error.message.contains(reason));

            reason.unwrap_or("a reason that this service does not know")
        })
        .collect();
    reasons.dedup();

    format!("Typst refuses the document: {}", reasons.join(", "))
}

#[cfg(test)]
mod tests {
    use typst::{
        foundations::{Bytes, NativeElement, Styles},
        model::DocumentElem,
        text::TextElem,
        visualize::VectorFormat,
    };

    use super::*;
    use crate::{elements::image, images::tests::drawing_with, tests::fonts};

    #[test]
    fn an_error_says_why_without_what_is_in_the_document() {
        let drawing = |content: &str| {
            let drawing = Bytes::from_string(drawing_with(content));

            image(drawing, VectorFormat::Svg.into(), Some("Tegning")).pack()
        };
        let error_from = |content: Content| {
            let mut title = Styles::new();
            title.set(DocumentElem::title, Some(TextElem::packed("Skjema")));

            make_pdf(&content.styled_with_map(title), &fonts()).unwrap_err()
        };

        for (content, reason) in [
            (
                drawing(r#"<image href="Kari-Nordmann.jpg" width="9" height="9"/>"#),
                "failed to load linked image",
            ),
            (
                drawing("<text y='9'>Kari \u{4e2d}</text>"),
                "could not be displayed with",
            ),
            (TextElem::packed("Kari \u{4e2d}"), "could not be displayed with"),
        ] {
            assert_eq!(error_from(content), format!("Typst refuses the document: {reason}"));
        }
    }
}
