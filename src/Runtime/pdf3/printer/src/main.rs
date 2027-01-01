//! Prints documents from standard input as PDFs, until there are no more. The README has the protocol.

mod answers;
mod blocks;
mod characters;
mod context;
mod document;
mod elements;
mod fonts;
mod images;
mod look;
mod map;
mod page;
mod pdf;
mod rich_text;
mod tables;
#[cfg(test)]
mod tests;
mod words;

use std::{
    env,
    error::Error,
    fs,
    io::{self, BufRead, Write},
    os::unix::process::CommandExt,
    panic,
    path::Path,
    process::Command,
};

use mimalloc::MiMalloc;
use rayon::ThreadPoolBuilder;
use rustix::{
    param::page_size,
    process::{Resource, Rlimit, getrlimit, setrlimit},
    time::{ClockId, clock_gettime},
};

use crate::{document::Document, fonts::Fonts, pdf::make_pdf};

/// Typst asks for memory in many small pieces, which this gives faster than the system does.
#[global_allocator]
static ALLOCATOR: MiMalloc = MiMalloc;

const MEGABYTE: u64 = 1024 * 1024;

/// Why a document is not printed.
#[derive(Debug, PartialEq)]
pub enum Unprintable {
    ForGood(String),
    ForNow(String),
}

impl<T: Into<String>> From<T> for Unprintable {
    fn from(reason: T) -> Self {
        Self::ForGood(reason.into())
    }
}

fn main() -> Result<(), Box<dyn Error + Send + Sync>> {
    /// The allocator would otherwise take 1 GB at once, and the limit would not count what is used of it. It reads this before
    /// the program starts.
    const ALLOCATOR_SETTING: &str = "MIMALLOC_ARENA_EAGER_COMMIT";

    if env::var_os(ALLOCATOR_SETTING).is_none() {
        let mut program = Command::new(env::current_exe()?);

        return Err(program
            .args(env::args_os().skip(1))
            .env(ALLOCATOR_SETTING, "0")
            .exec()
            .into());
    }

    let arguments: Vec<String> = env::args().skip(1).collect();
    let [fonts_dir, megabytes, seconds, megabytes_left] = &arguments[..] else {
        return Err("Usage: printer <fonts folder> <megabytes> <seconds> <megabytes left>".into());
    };
    let seconds: u64 = seconds.parse()?;
    let most_left = megabytes_left.parse::<u64>()? * MEGABYTE;
    limit(Resource::Data, megabytes.parse::<u64>()? * MEGABYTE);
    // Linux would otherwise save the memory of a process that is stopped, with what users have answered. Where it hands
    // that to another program, it ignores a limit of 0, but not of 1.
    limit(Resource::Core, 1);
    // The message can have a part of the document in it
    panic::set_hook(Box::new(|panic| {
        eprintln!(
            "Stopped at {}",
            panic.location().map(ToString::to_string).unwrap_or_default()
        );
    }));
    // pdf3 decides how many documents are printed at a time, by how many printers it has
    ThreadPoolBuilder::new()
        .num_threads(1)
        .use_current_thread()
        .build_global()?;

    let fonts = Fonts::load(Path::new(fonts_dir))?;
    let (mut input, mut output) = (io::stdin().lock(), io::stdout().lock());
    while let Some(document) = read_document(&mut input)? {
        let used = clock_gettime(ClockId::ProcessCPUTime);
        limit(Resource::Cpu, used.tv_sec.unsigned_abs() + 1 + seconds);

        let (status, content) = match print(&fonts, &document) {
            Ok(pdf) => (0, pdf),
            Err(Unprintable::ForGood(reason)) => (1, reason.into_bytes()),
            Err(Unprintable::ForNow(reason)) => (2, reason.into_bytes()),
        };
        // Before the answer, since the next document can come right after it. When none can, it only takes time.
        if most_left > 0 {
            drop(document);
            typst::comemo::evict(0);
            fonts.characters.forget();
        }
        let is_last = memory()? > most_left + content.len() as u64;

        output.write_all(&[status])?;
        output.write_all(&u32::try_from(content.len())?.to_le_bytes())?;
        output.write_all(&content)?;
        output.flush()?;
        if is_last {
            break;
        }
    }

    Ok(())
}

/// Linux stops the process with a signal when it has used the most processor time, and gives it no more memory than the limit.
fn limit(resource: Resource, most: u64) {
    let limit = Rlimit {
        current: Some(most),
        maximum: getrlimit(resource).maximum,
    };

    setrlimit(resource, limit).expect("the limit is lower than what the process may have");
}

/// The next document, or nothing when there are no more.
fn read_document(input: &mut impl BufRead) -> io::Result<Option<Vec<u8>>> {
    if input.fill_buf()?.is_empty() {
        return Ok(None);
    }
    let mut length = [0; 4];
    input.read_exact(&mut length)?;
    let mut document = vec![0; u32::from_le_bytes(length) as usize];
    input.read_exact(&mut document)?;

    Ok(Some(document))
}

/// The memory that the limit counts, in bytes.
fn memory() -> Result<u64, Box<dyn Error + Send + Sync>> {
    let pages = fs::read_to_string("/proc/self/statm")?;
    let data = pages.split(' ').nth(5).ok_or("Linux says nothing about the memory")?;

    Ok(data.parse::<u64>()? * page_size() as u64)
}

fn print(fonts: &Fonts, document: &[u8]) -> Result<Vec<u8>, Unprintable> {
    let document: Document = serde_json::from_slice(document).map_err(|error| {
        // The error's own message can have a value in it, and the app logs it
        let place = format!("line {} column {}", error.line(), error.column());

        format!("The document is not one that the printer knows, at {place}")
    })?;

    Ok(make_pdf(&page::document(&document, fonts)?, fonts)?)
}
