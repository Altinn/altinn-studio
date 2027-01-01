//! Fields: what the user has been asked for, and what they have answered.

use typst::{
    foundations::{Content, NativeElement, Packed, Smart::Custom},
    layout::{Alignment, Celled, Sides, Sizing},
    model::{ListElem, ListItem},
    text::{FontWeight, LinebreakElem, SpaceElem, TextElem},
};

use crate::{
    blocks::{COLUMN_GAP, block_of_text, description, own_size_image},
    context::Context,
    document::{self, Answer, Choice, Choices, Field, FileTransfer, LabelPlacement},
    elements::{
        Styled, block, border, columns, corners, drawn, icon, inset, join, labeled, line_below, parts_spacing, share,
        spacing, whole, wide_block,
    },
    look::{self, *},
    map::map,
    rich_text::{Flow, rich_text},
    words::{lines, text},
};

pub fn field(field: &Field, at: Context) -> Content {
    let look = look::field(field.kind, at.summary, at.cell);
    let label = |weight| label(field, weight, at);
    match &field.answer {
        Answer::List { items } if look.has_bullets => {
            whole(block(Content::sequence([label(REGULAR), list(items, at)])))
        }
        Answer::Choices(answer) => whole(block(Content::sequence([label(REGULAR), choices(answer, at)]))),
        Answer::Transfer(file) => return Content::sequence([label(REGULAR), transfer(file, at)]),
        Answer::Picture { data, alt } => {
            let picture = own_size_image(data, alt.as_deref(), 1.0, PICTURE_WIDTH, document::Alignment::Start, at);

            wide_block(join([Some(label(REGULAR)), picture.map(labeled)]))
        }
        // The attribution has to be where the map is
        Answer::Map(answer) => block(Content::sequence([label(SEMIBOLD), map(answer, at)])).with_breakable(false),
        _ => return field_of_text(field, &look, at),
    }
    .pack()
}

/// A field with an answer that is text.
fn field_of_text(field: &Field, look: &FieldLook, at: Context) -> Content {
    let answer = |at| answer_text(&field.answer, look.answer_weight, at);
    let placement = field.label_placement.or(look.label_placement);
    let content = match (&field.label, placement) {
        (Some(label), Some(LabelPlacement::SameLine)) => {
            let label = Content::sequence([rich_text(label, Flow::Inline, at), TextElem::packed(":")]);
            let description = field.description.as_ref().map(|text| description(text, GAP_WITHIN, at));
            if is_long(&field.answer) {
                // The description would look like a part of an answer above it that is as long as a text
                let space = description.unwrap_or_else(|| SpaceElem::shared().clone());

                Content::sequence([label, space, answer(at)])
            } else {
                join([
                    Some(label),
                    Some(SpaceElem::shared().clone()),
                    Some(answer(at)),
                    description,
                ])
            }
        }
        (Some(_), Some(LabelPlacement::Beside)) => {
            let half = at.with_width((at.line_width - COLUMN_GAP) / 2.0);
            let label = label(field, look.label_weight, half);

            columns([share(1.0), share(1.0)], COLUMN_GAP, [label, answer(half)]).pack()
        }
        _ => Content::sequence([label(field, look.label_weight, at), answer(at)]),
    };

    let field = if look.has_line_below {
        wide_block(content)
            .with_inset(Sides {
                bottom: Some(points(GAP_WITHIN).into()),
                ..Sides::default()
            })
            .with_stroke(line_below(Line::dashed(SUMMARY_LINE)))
    } else {
        block_of_text(content, at)
    };

    // A table is kept on one page itself
    if at.cell.is_some() {
        field.pack()
    } else {
        whole(field).pack()
    }
}

/// The label above an answer, with its help text.
fn label(field: &Field, weight: FontWeight, at: Context) -> Content {
    let label = field.label.as_ref().map(|label| {
        let label = rich_text(label, Flow::Block, at).weighted(weight);

        block(label).with_sticky(true).with_below(spacing(GAP_WITHIN)).pack()
    });
    let description = field.description.as_ref().map(|text| description(text, GAP_WITHIN, at));

    join([label, description])
}

fn answer_text(answer: &Answer, weight: Option<FontWeight>, at: Context) -> Content {
    let answer = match answer {
        Answer::None { content } => return lines(content, at).emph().colored(SUBTLE_TEXT),
        Answer::Value { content } => lines(content, at),
        Answer::Label { content } => rich_text(content, Flow::Inline, at),
        Answer::List { items } => {
            let items = items.iter().map(|item| rich_text(item, Flow::Inline, at));

            Content::sequence(
                items
                    .collect::<Vec<_>>()
                    .into_iter()
                    .enumerate()
                    .flat_map(|(index, item)| {
                        let line_break = (index > 0).then(|| LinebreakElem::shared().clone());

                        line_break.into_iter().chain([item])
                    }),
            )
        }
        _ => unreachable!("it is no text"),
    };

    match weight {
        Some(weight) => answer.weighted(weight),
        None => answer,
    }
}

/// Whether the answer takes more than about a line.
fn is_long(answer: &Answer) -> bool {
    const LINE: usize = 80;

    matches!(answer, Answer::Value { content } | Answer::Label { content } if content.chars().count() > LINE)
}

fn list(items: &[String], at: Context) -> Content {
    let at = at.narrower(LIST_INDENT);
    let items: Vec<_> = items
        .iter()
        .map(|item| Packed::new(ListItem::new(rich_text(item, Flow::Inline, at).weighted(MEDIUM))))
        .collect();
    if items.is_empty() {
        return Content::empty();
    }

    labeled(ListElem::new(items).with_spacing(Custom(points(GAP_WITHIN))).pack())
}

fn choices(choices: &Choices, at: Context) -> Content {
    // Each choice in a row has at least its part of it
    let in_line = if choices.is_row { choices.items.len() } else { 1 };
    let at = at.with_width((at.line_width + GAP_BETWEEN) / in_line as f64 - GAP_BETWEEN);
    let shown: Vec<_> = choices.items.iter().map(|item| choice(item, choices, at)).collect();
    let shown = if choices.is_row {
        columns(vec![Sizing::Auto; shown.len()], GAP_BETWEEN, shown).pack()
    } else {
        Content::sequence(shown.into_iter().map(|choice| block(choice).pack())).spaced(GAP_WITHIN)
    };

    labeled(shown)
}

fn choice(choice: &Choice, choices: &Choices, at: Context) -> Content {
    const BOX: f64 = 11.0;
    const GAP: f64 = 5.0;

    let (drawing, sign) = choice_box(choices.is_single, choice.is_chosen);
    let alt = if choice.is_chosen {
        &choices.chosen_alt
    } else {
        &choices.not_chosen_alt
    };
    let alt = at.alt(alt.as_deref()).unwrap_or(sign.into());
    let label = rich_text(&choice.content, Flow::Inline, at.narrower(BOX + GAP));
    // The box is beside the first line
    let label = block(label).with_inset(Sides {
        top: Some(points(2.5).into()),
        ..Sides::default()
    });

    columns(
        [Sizing::Auto, Sizing::Auto],
        GAP,
        [drawn(drawing, BOX, LINK, Some(&alt)), label.pack()],
    )
    .pack()
}

fn transfer(file: &FileTransfer, at: Context) -> Content {
    const INSET: f64 = 6.0;
    const ICON: f64 = 11.0;
    const GAP: f64 = 6.0;
    const STATUS_INSET: f64 = 5.0;

    let severity = severity(&file.severity);
    let at = at.narrower(2.0 * INSET + ICON + 2.0 * GAP + 2.0 * STATUS_INSET);
    let small = |content: &str, at: Context| text(content, at.with_size(SMALL_SIZE)).sized(SMALL_SIZE);
    let status = block(small(&file.status, at).colored(severity.text))
        .with_inset(inset(STATUS_INSET, 4.0))
        .with_radius(corners())
        .with_fill(Some(severity.fill.paint()));
    let status_width = at.shared.fonts.characters.width(&file.status) * SMALL_SIZE;
    let beside_status = at.narrower(status_width);
    let about = Content::sequence([
        text(&file.name, beside_status).weighted(MEDIUM),
        block(small(&file.id, beside_status).colored(SUBTLE_TEXT))
            .with_above(parts_spacing(LEADING))
            .pack(),
    ]);
    let cells = [icon(FILE_ICON, ICON, TEXT), about, status.pack()];
    let content = columns([Sizing::Auto, share(1.0), Sizing::Auto], GAP, cells)
        .with_align(Celled::Value(Custom(Alignment::HORIZON)))
        .pack();
    let frame = wide_block(content)
        .with_inset(inset(INSET, 6.0))
        .with_stroke(border(Line::solid(0.75, LINE)))
        .with_radius(corners());

    labeled(frame.pack())
}
