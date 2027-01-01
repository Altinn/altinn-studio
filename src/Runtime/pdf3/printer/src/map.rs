//! A map with what is on it, which is as wide as there is room for.

use typst::{
    foundations::{Content, NativeElement, Packed, Smart::Custom},
    layout::{Alignment, Axes, BoxElem, PlaceElem, Ratio, Rel, Sizing},
    visualize::{CurveClose, CurveComponent, CurveElem, CurveLine, CurveMove, FillRule},
};

use crate::{
    context::Context,
    document::{Map, Point, Shape},
    elements::{Styled, block, corners, decoration, full_width, icon, image, inset, labeled},
    images::picture,
    look::{Line, NO_MAP, PAPER, PIN, PIN_ICON, SHAPE, SMALL_SIZE, points},
    rich_text::{Flow, rich_text},
    words::{lines, text},
};

/// How wide the text of a label on the map can be.
const LABEL_WIDTH: f64 = 154.0;

/// The map is a picture of the location that the text below it gives.
pub fn map(map: &Map, at: Context) -> Content {
    const TILE: f64 = 256.0;

    let tiles = map.tiles.iter().filter_map(|tile| {
        let picture = picture("A piece of a map", &tile.data, at)?;
        let width = Ratio::new(TILE / map.width).into();
        let tile_image = image(picture.data, picture.format, None).with_width(Custom(width));
        let place = Point { x: tile.x, y: tile.y };

        Some(put(tile_image.pack(), place, 0.0, 0.0, map))
    });
    let shapes = map.shapes.iter().map(|lines| shape(lines, map));
    let markers = map.markers.iter().map(|&place| marker(place, map));
    let labels = map.labels.iter().map(|label| {
        let text = text(&label.content, at.with_width(LABEL_WIDTH).with_size(SMALL_SIZE));

        place_label(text, label.place, map)
    });
    let drawing: Vec<_> = tiles.chain(shapes).chain(markers).chain(labels).collect();
    let drawing = BoxElem::new()
        .with_width(Sizing::Rel(full_width()))
        .with_height(Custom(points(at.line_width * map.height / map.width).into()))
        .with_fill(Some(NO_MAP.paint()))
        .with_clip(true)
        .with_body(Some(Content::sequence(drawing)));

    let below = at.with_size(SMALL_SIZE);
    let location = map.location.as_ref().map(|location| lines(location, below));
    let attribution = rich_text(&map.attribution, Flow::Inline, below);
    let texts = location.into_iter().chain([attribution]);

    Content::sequence(
        [labeled(decoration(drawing.pack()))]
            .into_iter()
            .chain(texts.map(|text| labeled(text.sized(SMALL_SIZE)))),
    )
}

fn along(point: Point, map: &Map) -> Axes<Ratio> {
    Axes::new(Ratio::new(point.x / map.width), Ratio::new(point.y / map.height))
}

/// Puts something with its upper left corner so many points from a place.
fn put(content: Content, place: Point, right: f64, down: f64, map: &Map) -> Content {
    let along = along(place, map);

    PlaceElem::new(content)
        .with_dx(Rel::new(along.x, points(right)))
        .with_dy(Rel::new(along.y, points(down)))
        .pack()
}

fn marker(place: Point, map: &Map) -> Content {
    const SIZE: f64 = 36.0;
    /// How far down in the icon the pin's point is, as a part of the icon's height.
    const PIN_POINT: f64 = 0.906;

    put(icon(PIN_ICON, SIZE, PIN), place, -SIZE / 2.0, -SIZE * PIN_POINT, map)
}

fn shape(shape: &Shape, map: &Map) -> Content {
    let mut components = Vec::new();
    for line in &shape.lines {
        let mut points = line.iter().map(|&point| along(point, map).map(Into::into));
        let Some(start) = points.next() else {
            continue;
        };
        components.push(CurveComponent::Move(Packed::new(CurveMove::new(start))));
        components.extend(points.map(|end| CurveComponent::Line(Packed::new(CurveLine::new(end)))));
        if shape.is_area {
            components.push(CurveComponent::Close(Packed::new(CurveClose::new())));
        }
    }
    let curve = CurveElem::new(components)
        .with_fill(shape.is_area.then(|| SHAPE.thin_paint(0.2)))
        .with_fill_rule(FillRule::EvenOdd)
        .with_stroke(Custom(Some(Line::solid(2.0, SHAPE).stroke())));

    PlaceElem::new(curve.pack()).pack()
}

/// A text with its middle at the place.
fn place_label(text: Content, place: Point, map: &Map) -> Content {
    const INSET: f64 = 3.0;
    const WIDTH: f64 = LABEL_WIDTH + 2.0 * INSET;

    let text = BoxElem::new()
        .with_inset(inset(INSET, INSET))
        .with_fill(Some(PAPER.paint()))
        .with_radius(corners())
        .with_body(Some(text.sized(SMALL_SIZE)));
    let line = block(text.pack().aligned(Alignment::CENTER)).with_width(Custom(points(WIDTH).into()));

    put(line.pack(), place, -WIDTH / 2.0, 0.0, map)
}
