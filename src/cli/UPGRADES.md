# How studioctl upgrades an app

`studioctl app upgrade` moves an app to a newer version of what it is built on. This page says what the command
does to an app and what its answer means. How an upgrade is built, and how to write a migration, is in the
[engine's README](studioctl-server/Upgrade/README.md).

## The three upgrades

| Kind          | Moves the app                    |
| ------------- | -------------------------------- |
| `frontend-v4` | from app frontend 3 to 4         |
| `backend-v8`  | from v7 of the app library to v8 |
| `v9`          | from v8 of the app library to v9 |

With no kind, `studioctl app upgrade` reads the app directory and runs one upgrade. It chooses `backend-v8` for v7,
then `frontend-v4` for frontend 3, then `v9` for v8. The order matters because `v9` reads layouts as frontend 4
reads them. On v9 it resumes the v9 upgrade. If the files leave the choice unclear, the command asks for a kind
and changes nothing. You can always name a kind, for example `studioctl app upgrade backend-v8` to finish that step.

Both backend upgrades accept `Altinn.App.Api.Experimental` and `Altinn.App.Core.Experimental` and switch them to
the regular packages when moving to the next major version.

Inside the Altinn Studio repository, `v9` can replace packages with references to local projects. The command
recognizes the reference to Studio's `Altinn.App.Api` project and resumes `v9` on the next run.

## What the command does

- **It needs a clean Git tree**, so that everything the upgrade changes can be seen and undone with Git. With
  `--allow-dirty` it reads the files as they are.
- **It plans before it writes.** Every migration runs on a copy of the app in memory. Nothing is written to the
  app's folder until the whole plan exists, and a plan that failed is not applied. Use `--dry-run` to preview
  the verified plan without writing app files or staging changes.
- **It stages what it changed**, and leaves the changes unstaged with `--allow-dirty`. It makes no commit and
  pushes nothing.
- **It can be run again.** An upgrade that was applied in part, or stopped for a person, picks up where the app is.

**Run an app you do not trust inside a sandbox, even with `--dry-run`.** To know what the names in the app's C# code mean, `backend-v8`
and `v9` restore and compile the app's project in a private folder. A restore, MSBuild, analyzers and the app's
dependencies can run code. The private folder protects the app's folder from that, not the machine. `v9` also asks
the app's package sources which versions of its packages are published.

## What the answer means

In a terminal, each phase shows how long it has been running. Analysis and package resolution can run at the same
time. When the command finishes, it shows the outcome, what needs your attention and which files changed.
Several edits to the same file share one line. `A` means added, `M` modified and `D` deleted. The first eight paths
are shown by default. Use `--verbose` to see every path and the individual migration messages.

### Scripts and agents

Run `studioctl app upgrade --dry-run --json --summary` to preview the upgrade as one JSON object. Omit
`--dry-run` to apply it. Omit `--summary` to include the original `message`, `error` and `steps` fields as well.

- Check `report.outcome` and `exitCode`. The process exits with 0 for Completed **and Manual**, and 1 otherwise.
  A preview has the outcome of the plan and sets `report.dryRun` to true.
- `report.kind` identifies the selected upgrade. `sourceVersion` and `targetVersion` describe the app library or,
  for `frontend-v4`, the frontend. An unknown version is empty. A target can be just a major version.
- `report.changes` lists each planned path once, with its `operation` (Create, Replace or Delete), contributing
  `steps` and whether it was `applied` and `staged`. Inspect these flags even on failure. A write can stop after
  changing some files. `report.staged` is true when the command staged every changed file and there was at least one.
- `report.findings` contains failures, manual work and warnings. Use `kind` and `code` for decisions and `message`
  for the explanation. Each entry in `evidence` gives a path and, when known, a one-based line and a symbol.
- Prioritize findings whose `stepId` appears in `report.blockedBy`. When `report.retry` is true, resolve the
  blockers and repeat the explicit upgrade using `report.kind`.

| Outcome     | `exitCode` | Meaning                                                                               |
| ----------- | ---------- | ------------------------------------------------------------------------------------- |
| Completed   | 0          | All steps completed. A dry run leaves the plan unapplied.                             |
| Manual      | 3          | The report lists the work left for a person to do.                                    |
| Unsupported | 2          | The upgrade does not take this app, such as an app on another version. Nothing ran.   |
| Refused     | 1          | The upgrade did not start, such as a tree with local changes or a missing .NET SDK.   |
| Failed      | 1          | The upgrade could not be planned or applied. When planning fails, nothing is changed. |

A step that needs another step waits for it. When a step stops for a person, the steps that build on its changes
do not run, and the answer says which step they wait for. Do what the stopped step asks and run the upgrade again.

Warnings, to-dos and failures list the affected files, with line numbers and symbols when known. In `--json`,
each step message with locations includes an `evidence` array of objects with `path` and optional `line` and
`symbol` fields.
