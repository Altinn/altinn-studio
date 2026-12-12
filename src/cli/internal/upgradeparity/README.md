# Compare two installed v9 upgrade commands

The normal Go suite runs the comparator against synthetic results. The opt-in test runs both installed CLIs on
each snapshot. Use it to check a refactor against a known commit or to find the apps affected by a rule change.

## Prepare a private Linux worker

Run the test inside a disposable sandbox. An app, its build targets and its dependencies can execute code even
during an upgrade. Use a worker without credentials or deployment access. Limit network access to a pinned
package source, or mount an offline feed read-only and put a NuGet.Config in the parent of the temporary
directories. Use the same SDKs, feed and target versions throughout a comparison. The test creates temporary
homes and Git checkouts. It does not sandbox the commands or isolate malicious apps from one another.
Run one case per sandbox when comparing untrusted apps.

Build each CLI with `make dev-install` in [src/cli](../../README.md) at the commit being compared. Supply the two
`build/dev-home` directories. Keep the installations and snapshots read-only. The manifest contains one absolute
path to a snapshot root per line, without a Git directory or symbolic links. Keep the manifest and app data out
of the repository.

From src/cli run the following command inside the worker.

```sh
STUDIOCTL_PARITY_BASELINE=/installs/main \
STUDIOCTL_PARITY_CANDIDATE=/installs/candidate \
STUDIOCTL_PARITY_MANIFEST=/private/snapshots.txt \
go test -count=1 -timeout=1h -run '^TestPairedUpgrades$' -v ./internal/upgradeparity
```

## Read the result

Case numbers are one-based manifest line numbers. Failures list the differing checks without printing source
paths, tool output or app data. Use a single-entry manifest to investigate a difference in a private worker.

The test builds the original project once and runs `studioctl app upgrade v9 --json` on fresh copies of the same
input. It compares process and upgrade exit codes, output, warnings and manual actions including duplicates,
file paths, modes and bytes, empty directories, and the Git index. Only the semantic analysis timer and new
untracked build products in a project’s `bin` and `obj` directories are excluded. Each successful or manual
upgrade gets a build of its staged commit and a second upgrade. Different compiler diagnostics or a change
in rerun coverage also fail the test.

Matching failures establish that both versions handled the input alike. Count failed original builds separately
when reporting coverage. For quicker investigation, set `STUDIOCTL_PARITY_SKIP_BUILD=1` to omit the explicit
builds. The upgrade itself can still restore packages and run app code.
