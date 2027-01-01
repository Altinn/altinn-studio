# The printer

Makes the PDFs of Altinn apps with [Typst](https://typst.app). It reads a document, writes a PDF, forgets both and takes
the next one. [pdf3](../README.md) starts it and has all that a service needs.

- What a PDF says is up to the app's backend, in `Altinn.App.Core/Internal/Pdf/Content`. It says what things are and what
  they are in, and nothing about how they look.
- How that looks is decided here, from the [`Context`](src/context.rs) of each place: which summary or table it is in, how
  wide a line is and how large the text. The sizes, colors and distances are in [`look.rs`](src/look.rs), and the icons
  are from [Aksel](https://aksel.nav.no/ikoner) (MIT license).
- The content is made of Typst's elements in Rust. To run a template in Typst's own language takes a third of the time that
  a PDF takes.

Every PDF is PDF/A-2a and PDF/UA-1. What users and apps write should not stop a PDF: a character that no font has is
replaced. A picture that is missing, damaged or in a format that a PDF cannot have does stop it, since the PDF would be
stored without the picture. Pictures in the app's texts are not fetched. The PDF says what they are of.

## Protocol

```sh
printer <fonts folder> <megabytes> <seconds> <megabytes left>
```

It prints documents from standard input until that ends. Lengths are four bytes, the lowest first.

- In: the length of the document, and the document as JSON.
- Out: a status of one byte, the length of the rest, and the PDF or the reason that there is none.

| Status | Meaning                                                              |
| ------ | -------------------------------------------------------------------- |
| 0      | The PDF                                                              |
| 1      | The document can never be printed                                    |
| 2      | A picture is damaged, and may be whole when the app fetches it again |

The limits are the memory of the process and the processor time of each document. The system stops the process with a
signal when a document reaches one. 1,536 MB is enough for a neighbor notice to about 2,300 neighbors, which is 1,300
pages, and 256 MB for nearly all other documents.

Nothing of a document is left when the next one is printed, but the process keeps the memory for it. When that is more
than the megabytes that can be left, it ends with exit code 0 after the answer. With 0, it prints one document. When it
ends as the next document is sent, that has not been read and can be sent to another process.

Neither the reasons nor standard error have anything from the document.

## Try it

```sh
./fetch-fonts.sh <fonts folder>
cargo test
```

The script fetches 27 MB of fonts, all with the SIL Open Font License: Inter, which the app's own pages have, and Noto for
signs, emoji and the scripts that Inter lacks. [`fonts.sha256`](fonts.sha256) lists them in the order that they are tried
in, and the program does not start without all of them. A character that none of them has is printed as �.

`make check` formats, lints and tests the program, as CI does.

[`train.sh`](train.sh) finds out which code the documents in [`training`](training) use. The program is faster when the
compiler favors that:

```sh
./train.sh <fonts folder> <profile file>
RUSTFLAGS=-Cprofile-use=<profile file> cargo build --release
```

To print one document by hand:

```sh
python3 -c 'import struct, sys; d = open(sys.argv[1], "rb").read(); sys.stdout.buffer.write(struct.pack("<I", len(d)) + d)' \
  training/every-block.json | cargo run --release -- <fonts folder> 1536 30 0 | tail -c +6 >every-block.pdf
```

## From here to the worker

[`runtime-pdf3-printer-image.yaml`](../../../../.github/workflows/runtime-pdf3-printer-image.yaml) pushes the printer's
image from `main`. The worker has the one whose digest is in [`Dockerfile.worker`](../Dockerfile.worker), so a change here
reaches apps with a second pull request, which Renovate opens. When the worker's Go code has to change with it, such as
for another protocol, merge the printer first, and then move the digest and change the Go code in one pull request.

To try both before that, from `src`:

```sh
docker build -t printer Runtime/pdf3/printer
docker build --build-arg PRINTER_IMAGE=printer -f Runtime/pdf3/Dockerfile.worker .
```

## Changes to what apps send

Apps are upgraded one at a time, but all of them use the same version of this program. It must therefore go on printing
what every released version of the app library sends:

- What is added to [`document.rs`](src/document.rs) must be optional, and the PDF the same as before without it.
- pdf3 is deployed with the new printer before the app library that sends something new is released.
- [`tests/documents`](tests/documents) has examples of everything that an app can send. The app library's
  `DocumentFormatTests` writes them, and `cargo test` prints them. A change to the format gets a new file with the next
  number, and the file of a released version is never changed.
