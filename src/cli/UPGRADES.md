# How studioctl upgrades an app

An upgrade should answer three questions independently. What is true about the source? What is the tool doing now? Which edits landed and what still needs attention? The answers have different lifetimes. In particular, a rule that removes a legacy setting may also remove the evidence that prompted a manual check. Rerunning that rule cannot reconstruct the original report.

## Target architecture

```text
                              ordered .NET upgrade
checkout → source snapshot → inspect → analyze → plan → verify candidate
                │                                       │
                │                         findings + owned file changes
                │                                       │
                └──── check expected inputs ────────────┤
                                                        ├─ preview → discard candidate
                                                        └─ apply → guarded writes → optional staging

progress while running ──────→ CLI activity display
result and applied changes ──→ grouped summary, saved report, other clients
```

- The shared [app domain](../common/dotnet/Altinn.Studio.Common/src/Domain/App) describes what repository files prove. A resolved library version alone cannot tell an editor which of several package declarations it can safely rewrite. The version-specific upgrade owns that decision.
- Rules take the documents and facts they need. A task binding, for example, needs a task, its old layout mapping and the available data types. An ambiguous mapping should identify the affected task and keep the evidence needed to resolve it. A replacement has to be verified before a rule can retire its source.
- The engine owns ordering. Bind C# against the original dependencies, resolve the target, compose edits, materialize files for tools such as MSBuild and check the result. Group operations by the inputs they share. Preserve ordering where one transformation consumes the result of another. A failed prerequisite blocks dependent operations.
- The host owns checkout access. Compare expected content before applying changes and keep a record of actual writes. Stage only the changes the upgrade owns. Branches, commits and pushes belong to the caller.
- The CLI owns presentation. Show execution progress in time order and group the final report by the decisions a developer needs to make. A detector that finds ten uses of one removed API should return one finding with ten locations. A missing dependency and incompatible configuration require distinct actions, even within the same topic.

## How to extend the engine

Prefer a small transformation, one entry in the ordered upgrade and a focused test. Use a stable code, action and subject for a finding. Include relative locations and enough guidance for a client unfamiliar with the code. Avoid configuration values and source fragments. Keep changes separate from the report so a caller can retain a result without keeping app contents.

A preview and an application of the same inputs must make the same migration decisions. Never branch on preview mode inside an individual rule. A clean Git status does not confer ownership of previously generated code. If a developer edited a generated processor, preserve it and report the conflict. An incomplete manual port can coexist with safe changes. A failed run must leave the source intact before application starts.

## How to test changes

Use synthetic fixtures in the public suite. Exercise a clean tree, a dirty tree, an edited destination, cancellation and a second run. Check content, index entries, unresolved actions and the distinction between proposed, applied and staged changes. Test a client receiving progress while the server is blocked in a phase, including a disconnect and an unsupported preview endpoint.

For broader comparisons, use [Fleet](../tools/altinn-fleet/README.md) on disposable copies of the same app revisions with the same SDK and package versions. Compare baseline and candidate on separate copies. Count lost diagnostics, unexpected changes, compile errors and second-run edits separately. Keep deployed source, diffs and identifying results private. Turn each confirmed problem into a minimal synthetic regression test.

## What works today

From a standalone app checkout, these commands preview an upgrade, revisit one topic, apply the upgrade and inspect the latest saved result.

```sh
studioctl app upgrade v9 --dry-run
studioctl app upgrade report "Task settings"
studioctl app upgrade v9
studioctl app upgrade report --json
```

Preview works on current working files, even with uncommitted changes. Apply normally requires a clean checkout and stages the changed files. With `--allow-dirty` the CLI skips the clean check and leaves changes unstaged. Applying runs the plan again. The selected packages or the source may have changed between runs. A saved report cannot be applied as a patch.

The server streams v9 progress to clients that request `application/x-ndjson`. A slow reader may miss intermediate progress. Only the final result establishes completion. Preview has its own endpoint so an older server cannot mistake it for an apply request. Plain `app upgrade v9 --json` keeps its existing response shape. The report includes the engine version, source and candidate digests, proposed files, write and staging status, findings and checks. A blocked migration can require manual work without publishing any files. Check the migration status before proceeding.

Use `--verbose` for the full live diagnostic output. The CLI keeps the last ten reports for each checkout under the studioctl home directory. Use `report --run ID` with the ID printed at the end of the run. Locations refer to files at analysis time. Staleness checks cover the files in the change list. Some rules still emit only text. Their manual steps are indexed by name, and the detailed messages are available only during the run.

## Boundaries of the first implementation

- The common reader describes the source and candidate, including whether a readable app project was lost. It currently describes UI folders without detailed task bindings. The first settings edit stays in the CLI until the inputs and conflict rules are ready for shared use. The planner and version-specific rules still build into the .NET server.
- The workspace copies app files and skips Git metadata and standard build outputs. It refuses symbolic links. It derives changes by comparing the two trees. A future explicit record of edits per rule should also distinguish incidental tool output in nonstandard locations. The copy adds disk and hashing cost on large apps.
- Run upgrades only on trusted projects. Preview runs SDK tools and can access package sources and caches. A temporary directory provides no process isolation. External references, ancestor build settings or custom build targets can behave differently outside the checkout. Review the checks and build the result before deploying.
- A write conflict before application prevents publication. Installation is atomic per file. A later failure or cancellation can leave a partial application. Inspect the working tree and index before retrying.
