//! The fonts, and what else of Typst's world all documents have in common.

use std::{fs::File, io, path::Path};

use memmap2::Mmap;
use typst::{
    Library, LibraryExt, World,
    diag::{FileError, FileResult},
    foundations::{Bytes, Datetime, Duration},
    syntax::{FileId, Source},
    text::{Font, FontBook, FontFamily, FontList},
    utils::LazyHash,
};

use crate::characters::Characters;

pub struct Fonts {
    fonts: Vec<Font>,
    book: LazyHash<FontBook>,
    library: LazyHash<Library>,
    pub characters: Characters,
}

/// The names of the files with fonts come after their checksums, in the order that the fonts are tried in.
const CHECKSUMS: &str = include_str!("../fonts.sha256");

impl Fonts {
    /// A font that is missing would only show in the PDFs, as empty pages or characters that are replaced.
    pub fn load(folder: &Path) -> Result<Self, String> {
        let mut fonts = Vec::new();
        for name in CHECKSUMS.lines().filter_map(|line| line.split_whitespace().nth(1)) {
            let path = folder.join(name);
            let file = map_file(&path).map_err(|error| format!("{}: {error}", path.display()))?;
            let fonts_before = fonts.len();
            fonts.extend(Font::iter(file));
            if fonts.len() == fonts_before {
                return Err(format!("{} is not a font", path.display()));
            }
        }

        Ok(Self::new(fonts))
    }

    pub fn new(fonts: Vec<Font>) -> Self {
        Self {
            book: LazyHash::new(FontBook::from_fonts(&fonts)),
            library: LazyHash::new(Library::default()),
            characters: Characters::of(&fonts),
            fonts,
        }
    }

    /// In the order that they are tried in for each character. Typst looks through the fonts it is told about one by one,
    /// but guesses once when it has to choose itself.
    pub fn families(&self) -> FontList {
        let mut names = Vec::new();
        for font in &self.fonts {
            let name = font.info().family.as_str();
            if !names.contains(&name) {
                names.push(name);
            }
        }

        FontList(names.into_iter().map(FontFamily::new).collect())
    }
}

/// The processes that print share the memory that this takes, and most documents need little of what is in the fonts.
fn map_file(path: &Path) -> io::Result<Bytes> {
    let file = File::open(path)?;
    // SAFETY: nobody changes the fonts while the program runs.
    let content = unsafe { Mmap::map(&file) }?;

    Ok(Bytes::new(content))
}

/// There are no files besides the fonts.
impl World for Fonts {
    fn library(&self) -> &LazyHash<Library> {
        &self.library
    }

    fn book(&self) -> &LazyHash<FontBook> {
        &self.book
    }

    fn main(&self) -> FileId {
        unreachable!("only documents in Typst's own language start with a file")
    }

    fn source(&self, id: FileId) -> FileResult<Source> {
        Err(not_found(id))
    }

    fn file(&self, id: FileId) -> FileResult<Bytes> {
        Err(not_found(id))
    }

    fn font(&self, index: usize) -> Option<Font> {
        self.fonts.get(index).cloned()
    }

    /// Everything that depends on the time comes with the document, so that the same document always looks the same.
    fn today(&self, _offset: Option<Duration>) -> Option<Datetime> {
        None
    }
}

fn not_found(id: FileId) -> FileError {
    FileError::NotFound(id.vpath().get_without_slash().into())
}

#[cfg(test)]
mod tests {
    use std::{env, fs, process};

    use super::*;

    #[test]
    fn the_fonts_are_tried_in_the_order_of_the_list() {
        let [serif, mono] = ["Libertinus Serif", "DejaVu Sans Mono"].map(|family| {
            let is_wanted =
                |file: &&'static [u8]| Font::iter(Bytes::new(*file)).any(|font| font.info().family == family);

            typst_assets::fonts().find(is_wanted).unwrap()
        });
        let folder = env::temp_dir().join(format!("order-of-fonts-{}", process::id()));
        fs::create_dir_all(&folder).unwrap();
        for (index, line) in CHECKSUMS.lines().enumerate() {
            let name = line.split_whitespace().nth(1).unwrap();
            fs::write(folder.join(name), if index == 0 { serif } else { mono }).unwrap();
        }

        let fonts = Fonts::load(&folder);

        fs::remove_dir_all(&folder).unwrap();
        let families = fonts.unwrap().families();
        assert_eq!(
            families.0,
            ["Libertinus Serif", "DejaVu Sans Mono"].map(FontFamily::new)
        );
    }
}
