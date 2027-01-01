use std::io::Cursor;

use image::ImageReader;
use typst_library::{
    foundations::Bytes,
    foundations::{Content, NativeElement},
    visualize::{
        ExchangeFormat, ImageElem, ImageFormat, PixelEncoding, PixelFormat, RasterImage, SvgImage, VectorFormat,
    },
};
use usvg::{Group, ImageKind, Node};
use zune_jpeg::{
    JpegDecoder,
    zune_core::{bytestream::ZCursor, colorspace::ColorSpace},
};

use crate::{
    Unprintable,
    context::Context,
    document::File,
    elements::{decoration, image},
};

/// A small file can have more pixels than there is memory for. This is more than a page needs at 1,000 to the inch.
const MOST_PIXELS: u64 = 100_000_000;
const TOO_MANY_PIXELS: Flaw = Flaw::Unsupported("more than 100 million pixels");

pub struct Picture {
    pub data: Bytes,
    pub format: ImageFormat,
    /// In pixels.
    pub width: f64,
}

/// Why a picture cannot be printed.
#[derive(Debug, PartialEq)]
pub enum Flaw {
    /// It is not a whole picture. What a web server sends in place of one is not either.
    Damaged,
    /// With what it is that a PDF cannot have.
    Unsupported(&'static str),
}

/// An image from the document, or nothing when it stops the PDF. It is decoration to a screen reader when the app does not
/// say what it is of. The size can depend on the image's own width.
pub fn shown_image(
    name: &str,
    file: &File,
    alt: Option<&str>,
    at: Context,
    size: impl FnOnce(ImageElem, f64) -> ImageElem,
) -> Option<Content> {
    let picture = picture(name, file, at)?;
    let alt = at.alt(alt);
    let image = size(image(picture.data, picture.format, alt.as_deref()), picture.width).pack();

    Some(if alt.is_none() { decoration(image) } else { image })
}

/// The picture in a file, or nothing when it stops the PDF.
pub fn picture(name: &str, file: &File, at: Context) -> Option<Picture> {
    let flaw = match read(file.0.clone()) {
        Ok(picture) => return Some(picture),
        Err(flaw) => flaw,
    };
    let mut reason = at.shared.unprintable.borrow_mut();
    match flaw {
        Flaw::Damaged => {
            reason.get_or_insert_with(|| Unprintable::ForNow(format!("{name} is damaged")));
        }
        // This stops the document also when the damaged ones are whole
        Flaw::Unsupported(kind) => {
            *reason = Some(Unprintable::ForGood(format!(
                "{name} cannot be in a PDF, since it is {kind}"
            )));
        }
    }

    None
}

fn read(data: Bytes) -> Result<Picture, Flaw> {
    if let Some(format) = ExchangeFormat::detect(&data) {
        return read_raster(data, format);
    }

    match image::guess_format(&data) {
        Ok(format) => Err(Flaw::Unsupported(format.to_mime_type())),
        Err(_) => read_svg(data),
    }
}

fn read_raster(data: Bytes, format: ExchangeFormat) -> Result<Picture, Flaw> {
    let pixels = pixels_in(ImageReader::with_format(Cursor::new(&data), format.into()));
    if pixels.ok_or(Flaw::Damaged)? > MOST_PIXELS {
        return Err(TOO_MANY_PIXELS);
    }

    let image = RasterImage::plain(data.clone(), format).map_err(|_| Flaw::Damaged)?;
    if format == ExchangeFormat::Jpg && !has_end(&data) {
        return Err(Flaw::Damaged);
    }

    let width = f64::from(image.width());
    if format != ExchangeFormat::Jpg || !is_for_printing_ink(&data) {
        return Ok(Picture {
            data,
            format: format.into(),
            width,
        });
    }

    let pixels = PixelFormat {
        encoding: PixelEncoding::Rgb8,
        width: image.width(),
        height: image.height(),
    };

    Ok(Picture {
        data: Bytes::new(image.dynamic().to_rgb8().into_raw()),
        format: pixels.into(),
        width,
    })
}

/// Whether a JPEG goes on to its end. The decoder makes up what is missing.
fn has_end(jpeg: &[u8]) -> bool {
    const END: u8 = 0xd9;

    let is_marker = |pair: &[u8]| pair[0] == 0xff && !matches!(pair[1], 0 | 0xd0..=0xd7 | 0xff);
    let mut rest = &jpeg[2..];
    while let Some(marker) = rest.windows(2).position(is_marker) {
        rest = &rest[marker + 1..];
        rest = match *rest {
            [END, ..] => return true,
            // The part can have a small copy of the picture in it, with an end of its own
            [_, high, low, ..] => {
                let length = usize::from(u16::from_be_bytes([high, low]));

                rest.get(1 + length..).unwrap_or_default()
            }
            _ => return false,
        };
    }

    false
}

/// Whether the colors of a JPEG are amounts of ink, which PDF/A only allows with a profile of the ink.
fn is_for_printing_ink(jpeg: &[u8]) -> bool {
    let mut decoder = JpegDecoder::new(ZCursor::new(jpeg));

    decoder.decode_headers().is_ok() && matches!(decoder.input_colorspace(), Some(ColorSpace::CMYK | ColorSpace::YCCK))
}

fn read_svg(data: Bytes) -> Result<Picture, Flaw> {
    let image = SvgImage::new(data.clone()).map_err(|_| Flaw::Damaged)?;
    if count_pixels(image.tree().root()) > MOST_PIXELS {
        return Err(TOO_MANY_PIXELS);
    }

    Ok(Picture {
        data,
        format: VectorFormat::Svg.into(),
        width: image.width(),
    })
}

/// The pixels of all the pictures in a drawing.
fn count_pixels(group: &Group) -> u64 {
    let count = |node: &Node| {
        let mut pixels = match node {
            Node::Group(group) => count_pixels(group),
            Node::Image(image) => match image.kind() {
                ImageKind::JPEG(data) | ImageKind::PNG(data) | ImageKind::GIF(data) | ImageKind::WEBP(data) => {
                    let reader = ImageReader::new(Cursor::new(data.as_slice()))
                        .with_guessed_format()
                        .ok();

                    reader.and_then(pixels_in).unwrap_or_default()
                }
                ImageKind::SVG(_) => 0,
            },
            _ => 0,
        };
        // Drawings in the drawing, and what is in masks and patterns
        node.subroots(|group| pixels += count_pixels(group));

        pixels
    };

    group.children().iter().map(count).sum()
}

fn pixels_in(reader: ImageReader<Cursor<&[u8]>>) -> Option<u64> {
    let (width, height) = reader.into_dimensions().ok()?;

    Some(u64::from(width) * u64::from(height))
}

#[cfg(test)]
pub mod tests {
    use base64::{Engine, prelude::BASE64_STANDARD};

    use super::*;

    /// 16 pixels wide and 8 high, in the colors of printing ink, with a note that says to turn it on its side.
    pub const PHOTO_FOR_PRINTING_INK: &[u8] = include_bytes!("../tests/photo-for-printing-ink.jpg");

    fn read(image: impl AsRef<[u8]>) -> Result<Picture, Flaw> {
        super::read(Bytes::new(image.as_ref().to_vec()))
    }

    fn flaw_of(image: impl AsRef<[u8]>) -> Option<Flaw> {
        read(image).err()
    }

    pub fn drawing_with(content: &str) -> String {
        format!(r#"<svg xmlns="http://www.w3.org/2000/svg" width="9" height="9">{content}</svg>"#)
    }

    #[test]
    fn the_width_is_in_the_pixels_that_the_image_says_it_has() {
        let image = r#"<svg xmlns="http://www.w3.org/2000/svg" width="120" height="60" viewBox="0 0 10 5"/>"#;

        assert_eq!(read(image).unwrap().width, 120.0);
    }

    #[test]
    fn what_is_not_a_whole_image_is_damaged() {
        let photo = ordinary_photo();

        for image in [b"".as_slice(), b"<html><p>Nede</p></html>", &photo[..photo.len() / 2]] {
            assert_eq!(flaw_of(image), Some(Flaw::Damaged), "{image:?}");
        }
    }

    #[test]
    fn a_photo_is_damaged_when_the_file_stops_anywhere_before_its_end() {
        let small = ordinary_photo();
        let length = u16::try_from(small.len() + 2).unwrap().to_be_bytes();
        let photo = [&small[..2], &[0xff, 0xe1], &length, &small, &small[2..]].concat();
        let end = photo.len();

        for whole in [photo.clone(), [&photo, b"\0\0".as_slice()].concat()] {
            assert_eq!(flaw_of(whole), None);
        }
        for stop in [end - 1, end - 2, end - 9] {
            assert_eq!(flaw_of(&photo[..stop]), Some(Flaw::Damaged), "{stop} of {end}");
        }
    }

    #[test]
    fn an_image_in_another_format_is_unsupported() {
        assert_eq!(flaw_of("BM bilde"), Some(Flaw::Unsupported("image/bmp")));
        assert_eq!(flaw_of("\0\0\0\x20ftypavif"), Some(Flaw::Unsupported("image/avif")));
    }

    #[test]
    fn a_photo_in_the_colors_of_printing_ink_becomes_red_green_and_blue_and_the_right_way_up() {
        let picture = read(PHOTO_FOR_PRINTING_INK).unwrap();
        let pixels = PixelFormat {
            encoding: PixelEncoding::Rgb8,
            width: 8,
            height: 16,
        };

        assert_eq!((picture.format, picture.width), (pixels.into(), 8.0));
        assert!(picture.data[0] > picture.data[1] + 100, "{:?}", &picture.data[..3]);
    }

    fn ordinary_photo() -> Vec<u8> {
        let mut photo = Cursor::new(Vec::new());
        image::DynamicImage::new_rgb8(4, 4)
            .write_to(&mut photo, image::ImageFormat::Jpeg)
            .unwrap();

        photo.into_inner()
    }

    #[test]
    fn an_ordinary_photo_stays_the_file_that_it_is() {
        let picture = read(ordinary_photo()).unwrap();

        assert_eq!(picture.data.as_slice(), ordinary_photo());
    }

    fn photo_with_too_many_pixels() -> Vec<u8> {
        let mut photo = ordinary_photo();
        // The height and the width, after the length and the depth
        let frame = photo
            .windows(2)
            .position(|marker| matches!(marker, [0xff, 0xc0..=0xc2]))
            .unwrap();
        photo[frame + 5..frame + 9].copy_from_slice(&[0x28, 0, 0x28, 0]);

        photo
    }

    #[test]
    fn an_image_with_more_pixels_than_there_is_memory_for_is_unsupported() {
        assert_eq!(flaw_of(photo_with_too_many_pixels()), Some(TOO_MANY_PIXELS));
    }

    #[test]
    fn the_pixels_of_a_drawing_are_those_of_the_pictures_anywhere_in_it() {
        let photo = BASE64_STANDARD.encode(PHOTO_FOR_PRINTING_INK);
        let image = format!(r#"<image href="data:image/jpeg;base64,{photo}" width="9" height="9"/>"#);
        let inner = BASE64_STANDARD.encode(drawing_with(&image));
        let drawing = drawing_with(&format!(
            r##"{image}<g opacity="0.5">{image}</g><image href="data:image/svg+xml;base64,{inner}" width="9" height="9"/>
            <mask id="m">{image}</mask><rect width="9" height="9" mask="url(#m)"/>"##
        ));
        let drawing = SvgImage::new(Bytes::from_string(drawing)).unwrap();

        assert_eq!(count_pixels(drawing.tree().root()), 4 * 16 * 8);
    }

    #[test]
    fn a_drawing_with_more_pixels_than_there_is_memory_for_is_unsupported() {
        let photo = BASE64_STANDARD.encode(photo_with_too_many_pixels());
        let image = format!(r#"<image href="data:image/jpeg;base64,{photo}" width="9" height="9"/>"#);

        assert_eq!(flaw_of(drawing_with(&image)), Some(TOO_MANY_PIXELS));
    }
}
