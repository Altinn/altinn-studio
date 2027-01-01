#!/bin/sh
# Finds out which code the documents in `training` use, so that the compiler can favor it. Needs
# `rustup component add llvm-tools`. The profile only fits a build without --target: Cargo gives functions other names
# with it, and the compiler does not say so.
#
# Usage: ./train.sh <fonts folder> <profile file>
#        RUSTFLAGS=-Cprofile-use=<profile file> cargo build --release
set -eu

fonts=$1
profile=$2
counts=$(mktemp -d)
trap 'rm -r "$counts"' EXIT
host=$(rustc -vV | sed -n 's/^host: //p')
target=${CARGO_TARGET_DIR:-target}/training

# The length as four bytes, the lowest first, and the document
send() {
    length=$(wc -c <"$1")
    for shift in 0 8 16 24; do
        # shellcheck disable=SC2059 # the format is the byte itself
        printf "\\$(printf %03o $((length >> shift & 255)))"
    done
    cat "$1"
}

RUSTFLAGS="-Cprofile-generate=$counts" cargo build --release --target-dir "$target"
set -- training/*.json
# One after another in the same process, as in production
pdfs=$(
    for _ in 1 2 3; do
        for document in "$@"; do
            send "$document"
        done
    done | "$target/release/printer" "$fonts" 1536 30 192 | LC_ALL=C grep -ao '%PDF-' | wc -l
)
# The profile would lack what a document that was not printed uses, and nothing else would say so
if [ "$pdfs" -ne $((3 * $#)) ]; then
    echo "The printer made $pdfs PDFs of $((3 * $#)) documents" >&2
    exit 1
fi
"$(rustc --print sysroot)/lib/rustlib/$host/bin/llvm-profdata" merge -o "$profile" "$counts"
