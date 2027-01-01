//! How the program answers, and what one document can do to the next one.

use std::{
    env, fs,
    io::{Read, Write},
    ops::Range,
    os::unix::process::ExitStatusExt,
    path::PathBuf,
    process::{self, Child, Command, ExitStatus, Stdio},
    thread,
    time::Duration,
};

use base64::{Engine, prelude::BASE64_STANDARD};
use serde_json::{Value, json};

/// The program with a font for each that it needs. All of them are the same one, which Typst itself comes with.
struct Printer {
    process: Child,
    fonts: PathBuf,
}

impl Printer {
    fn start(name: &str, megabytes: u32, seconds: u32, megabytes_left: u32) -> Self {
        let fonts = env::temp_dir().join(format!("{name}-{}", process::id()));
        fs::create_dir_all(&fonts).unwrap();
        for line in include_str!("../fonts.sha256").lines() {
            let name = line.split_whitespace().nth(1).unwrap();
            fs::write(fonts.join(name), typst_assets::fonts().next().unwrap()).unwrap();
        }
        let process = Command::new(env!("CARGO_BIN_EXE_printer"))
            .arg(&fonts)
            .args([megabytes, seconds, megabytes_left].map(|number| number.to_string()))
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .unwrap();

        Self { process, fonts }
    }

    fn send(&mut self, document: &str) {
        let input = self.process.stdin.as_mut().unwrap();
        input
            .write_all(&u32::try_from(document.len()).unwrap().to_le_bytes())
            .unwrap();
        input.write_all(document.as_bytes()).unwrap();
    }

    /// The status and the content of the answer, or nothing when the program ends instead.
    fn print(&mut self, document: &str) -> Option<(u8, Vec<u8>)> {
        self.send(document);
        let output = self.process.stdout.as_mut().unwrap();
        let mut start = [0; 5];
        output.read_exact(&mut start).ok()?;
        let [status, length @ ..] = start;
        let mut content = vec![0; u32::from_le_bytes(length) as usize];
        output.read_exact(&mut content).unwrap();

        Some((status, content))
    }

    /// The PDF, without what says when it was made.
    fn pdf(&mut self, document: &str) -> String {
        let (status, pdf) = self.print(document).unwrap();
        assert_eq!(status, 0);
        let pdf = String::from_utf8_lossy(&pdf);
        let is_time = |line: &&str| !["Date", "/ID", "InstanceID"].iter().any(|name| line.contains(name));

        pdf.lines().filter(is_time).collect::<Vec<_>>().join("\n")
    }

    /// How the program ended by itself, while it could be sent more documents.
    fn wait(&mut self) -> ExitStatus {
        // It can take long on a busy machine
        for _ in 0..6000 {
            if let Some(status) = self.process.try_wait().unwrap() {
                return status;
            }
            thread::sleep(Duration::from_millis(10));
        }
        panic!("it waits for another document");
    }

    /// How the program ended, and what it wrote to standard error.
    fn end(&mut self) -> (ExitStatus, String) {
        drop(self.process.stdin.take());
        let mut errors = String::new();
        self.process.stderr.take().unwrap().read_to_string(&mut errors).unwrap();

        (self.process.wait().unwrap(), errors)
    }
}

impl Drop for Printer {
    fn drop(&mut self) {
        let _ = self.process.kill();
        let _ = self.process.wait();
        fs::remove_dir_all(&self.fonts).unwrap();
    }
}

const SIGABRT: i32 = 6;
const SIGXCPU: i32 = 24;

fn document_with(blocks: Value) -> String {
    json!({ "language": "nb", "name": "Test", "heading": "Test", "blocks": blocks }).to_string()
}

fn document_with_fields(count: usize) -> String {
    document_with_names("Kari", count)
}

fn document_with_names(name: &str, count: usize) -> String {
    let field = |index: usize| {
        json!({
            "type": "field", "label": "Navn", "answer": { "type": "value", "content": format!("{name} {index}") },
        })
    };

    document_with((0..count).map(field).collect())
}

fn document_with_image(file: &str) -> String {
    document_with(json!([{ "type": "image", "data": BASE64_STANDARD.encode(file) }]))
}

#[test]
fn a_document_that_cannot_be_printed_is_refused_and_the_next_one_is_printed() {
    let mut printer = Printer::start("refused", 1536, 30, 192);

    for (document, status, reason) in [
        (
            "Kari".into(),
            1,
            "The document is not one that the printer knows, at line 1 column 1",
        ),
        (
            document_with_image("BM bilde"),
            1,
            "An image cannot be in a PDF, since it is image/bmp",
        ),
        (document_with_image("ikke et bilde"), 2, "An image is damaged"),
    ] {
        assert_eq!(printer.print(&document), Some((status, reason.into())));
    }
    assert!(printer.pdf(&document_with_fields(1)).starts_with("%PDF"));
    let (status, errors) = printer.end();
    assert!(status.success());
    assert_eq!(errors, "");
}

#[test]
fn a_pdf_is_the_same_whatever_was_printed_before_it() {
    let names = document_with_fields(20);
    let other = document_with(json!([{ "type": "text", "content": "## Ærfugl\n\n- 中\n- $" }]));
    let mut printer = Printer::start("same", 1536, 30, 192);

    let first = printer.pdf(&names);
    printer.pdf(&other);
    printer.print(&document_with_image("ikke et bilde"));
    assert!(printer.pdf(&names) == first);
    assert!(printer.pdf(&names) == first);
}

#[test]
fn a_document_that_needs_more_than_its_memory_or_time_stops_the_program_and_nothing_of_it_is_written() {
    for (name, megabytes, seconds, signal) in [("memory", 64, 30, SIGABRT), ("time", 4096, 1, SIGXCPU)] {
        let mut printer = Printer::start(name, megabytes, seconds, 192);

        assert_eq!(printer.print(&document_with_fields(50_000)), None, "{name}");
        let (status, errors) = printer.end();
        assert_eq!(status.signal(), Some(signal), "{name}: {status} {errors}");
        assert!(!status.core_dumped() && !errors.contains("Kari"), "{name}: {errors}");
    }
}

#[test]
fn the_time_that_the_documents_before_took_does_not_count() {
    let mut printer = Printer::start("times", 1536, 1, 192);
    // Each takes a good part of a second, but none of them a whole one
    let document = document_with_fields(if cfg!(debug_assertions) { 60 } else { 3000 });

    for _ in 0..12 {
        printer.pdf(&document);
    }
}

#[test]
fn a_document_leaves_nothing_in_memory() {
    let mut printer = Printer::start("memory-left", 1536, 30, 192);
    let mut memory_after = |documents: Range<u32>| {
        for index in documents {
            printer.pdf(&document_with_names(&format!("Kari{index}"), 100));
        }
        let status = fs::read_to_string(format!("/proc/{}/status", printer.process.id())).unwrap();
        let data = status.lines().find_map(|line| line.strip_prefix("VmData:")).unwrap();

        data.trim().trim_end_matches(" kB").parse::<u32>().unwrap() / 1024
    };

    let [first, last] = [0..2, 2..14].map(&mut memory_after);
    assert!(last < first + 10, "{first} MB became {last} MB");
}

#[test]
fn the_program_ends_when_a_document_leaves_more_memory_than_it_may() {
    let small = document_with_fields(10);
    let large = document_with_fields(10_000);

    for (name, megabytes_left, documents) in [("192", 192, vec![&small, &small, &large]), ("0", 0, vec![&small])] {
        let mut printer = Printer::start(name, 1536, 30, megabytes_left);

        for document in documents {
            printer.pdf(document);
        }
        assert!(printer.wait().success());
    }
}
