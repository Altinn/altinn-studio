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
