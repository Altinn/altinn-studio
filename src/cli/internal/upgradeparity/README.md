# Compare two installed v9 upgrade commands

Use a short manifest to test a change to a rule. Use the full corpus when preparing for review.
The normal Go suite exercises the comparator on synthetic results. The installed comparison is opt-in.

## Set up the comparison

Run inside a disposable Linux worker suitable for the apps you are testing. The commands inherit the
worker's environment. Restore, build targets and dependencies can execute code. Use a worker without
credentials or deployment access. Keep app sources, paths, output and diffs private.

Build each CLI with `make dev-install` in [src/cli](../../README.md) at the commit being compared. Supply the two
`build/dev-home` directories. The manifest contains one absolute path per line to a repository snapshot
without a Git directory or symbolic links. Keep the installations and snapshots read-only.

Each worker reuses one server per installation and shares the normal .NET caches. Every case starts with
fresh copies of the same input. Use the same SDKs and package sources throughout. A private or incomplete
feed can make two commands appear to agree by forcing both to take the syntax-only path. First try a
manifest that includes an app known to build with additional dependencies, a manual outcome, an interrupted
upgrade and an unsupported version. Investigate unexpected failures before expanding the run.

Run from src/cli. Start with one worker. Increase the count if the machine has enough memory for more
servers and concurrent builds. Go's `-parallel` limit also applies.

```sh
STUDIOCTL_PARITY_BASELINE=/installs/main \
STUDIOCTL_PARITY_CANDIDATE=/installs/candidate \
STUDIOCTL_PARITY_MANIFEST=/private/snapshots.txt \
STUDIOCTL_PARITY_WORKERS=2 \
go test -count=1 -timeout=2h -run '^TestPairedUpgrades$' -v ./internal/upgradeparity
```

## Interpret a difference

The last number of a case name is the one-based manifest line. Failures name the differing checks.
Use a single-entry manifest to investigate a difference in private.

The test builds the original app project when present and runs `studioctl app upgrade v9 --json` on
both copies. It compares exits, output, warnings and manual actions including duplicates, files, modes,
empty directories and the Git index. It excludes the semantic analysis timer and new untracked build
products under each project's `bin` and `obj`. A command that stops before returning JSON leaves a gap
in coverage, even if both commands stopped.

After a completed or manual upgrade the test checks that the commit, index and build clone all match
the measured tree. It builds the clone and repeats the upgrade on the working copy. It compares compiler
diagnostics and the package versions and hashes in `App/obj/project.assets.json`. Investigate changes to
the selected target, missing restore results and differences in rerun coverage. Apps that place their
build output elsewhere need a separate package check.

Read the passing build counts for the original, baseline and candidate separately. A lost passing build
needs investigation even if other builds improved. Matching failures establish how the commands handled
an input. They do not establish that the app works. For quicker investigation, set
`STUDIOCTL_PARITY_SKIP_BUILD=1` to omit the explicit builds. The upgrade can still restore packages and
run app code.
