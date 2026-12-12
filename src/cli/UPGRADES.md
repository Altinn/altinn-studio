# How studioctl upgrades an app

An upgrade has three outputs with different lifetimes. Progress describes what is happening now. A plan contains the proposed edits and the reasons behind them. A receipt records which changes reached the checkout and the Git index. A later run may see completely different inputs, especially after a rule removes the file that prompted a manual check.

## Follow one change through the code

Suppose one layout set is used by two tasks. Both need their own settings in v9. The original mapping is the only evidence linking them.

1. The [task binding reader](../common/dotnet/Altinn.Studio.Common.AppEditing/TaskBindingReader.cs) describes the process and the declared data types. A duplicate declaration remains visible to callers.
2. [LayoutSetMigration.Plan](upgrade/v8Tov9/LayoutSetsMigration/LayoutSetMigration.cs) takes those facts and a collection of UI files. It computes both copies, checks for collisions and uses [TaskSettings](../common/dotnet/Altinn.Studio.Common.AppEditing/TaskSettings.cs) to edit the relevant settings while preserving unrelated bytes. An ambiguous binding produces a finding. The rule keeps inputs that a developer still needs.
3. [LayoutMigrations](upgrade/v8Tov9/LayoutMigrations.cs) orders the conversion after every consumer of the old mapping. The rule ID `layouts.tasks` connects its progress, diagnostics, findings and file changes.
4. The [pipeline](upgrade/MigrationPipeline.cs) runs rules against a private tree. The [journal](upgrade/ChangeJournal.cs) checks each input revision and records the owners of each change. The [engine](upgrade/UpgradeEngine.cs) verifies the final tree and returns a [plan](upgrade/UpgradePlan.cs).
5. The [host](studioctl-server/Studioctl/AppUpgradeService.cs) decides whether to apply it. The [CLI](internal/cmd/app_upgrade.go) displays progress and saves the structured result. The [in-memory tests](upgrade-tests/v8Tov9/LayoutSetMigrationTests.cs) exercise the mapping itself. The [engine tests](upgrade-tests/UpgradeEngineTests.cs) cover the same decision through the public API.

```text
App files ──► snapshot ──► private working tree ──► verified plan
                  │              ▲       │               ├── dispose for preview
                  │         typed facts  │               └── apply once ──► written paths
                  │                      ▼                                      │
                  └──────────────► ordered rules                        host may stage
                                         │                                      │
                              activities and findings ──────────────► run report
```

## Use the engine from a host

The [AppUpgrade project](upgrade/Altinn.Studio.AppUpgrade.csproj) references the app domain and editing library. It has no dependency on the HTTP server, Git or the Go client. A host supplies its own checkout, cancellation and progress observer. This example previews a standalone app with a reference to the project.

```csharp
using Altinn.Studio.AppUpgrade;

using var plan = await new UpgradeEngine().Plan(
    new UpgradeRequest(args[0], UpgradeTarget.V9),
    progress => Console.WriteLine($"{progress.Phase}  {progress.Activity}")
);

Console.WriteLine($"{plan.Outcome}  {plan.Changes.Count} proposed files");
foreach (var finding in plan.Findings)
    Console.WriteLine($"{finding.Severity}  {finding.Title}");
```

A caller that wants to write the changes can invoke `plan.Apply()` before disposal if `plan.CanApply` is true. A manual outcome can include safe edits or a blocked prerequisite. Inspect `Checks`, `MigrationBlocked` and `CanApply` separately. A failed or unsupported upgrade has no proposal to install. Selecting a branch, committing and pushing belong to the host.

The engine revalidates the complete source snapshot by default. The local server applies immediately with `UpgradeValidation.Destinations` so unrelated edits can coexist. Both modes check the whole write set before touching the first destination, check again per file and install replacements before deletions. Each replacement is atomic. Cancellation or an I/O error can still interrupt a multi-file application. `AppliedPaths` records completed writes even if an observer throws. Inspect the checkout and plan again before retrying.

## Add a migration

Start with the smallest transformation that can make one decision. Keep reusable repository facts and version-independent document operations in [AppEditing](../common/dotnet/Altinn.Studio.Common.AppEditing). Keep the decision to change a v8 app and the guidance for v9 in [the v9 rules](upgrade/v8Tov9). The [common app description](../common/dotnet/Altinn.Studio.Common/src/Domain/App) is read for the source and candidate. A resolved library version alone cannot tell a rule which package declaration is safe to edit.

[The v9 entry point](upgrade/v8Tov9/V8Tov9Upgrade.cs) shows the order. Bind C# against the original dependencies before replacing them. Resolve the target packages before using their version. Convert conditional rendering and calculations before retiring legacy rule files. Simplify generated C# names only after checking the target configurations.

For a rule with its own inputs, add a `Migration` to the appropriate ordered sequence. This is the index conversion in [AppMigrations](upgrade/v8Tov9/AppMigrations.cs).

```csharp
yield return new Migration(
    "app.indexCshtml",
    "Index.cshtml",
    "No changes",
    async context => await new IndexCshtmlMigrator(projectFolder).Plan(context.CancellationToken)
);
```

- Return a [MigrationResult](upgrade/MigrationResult.cs) with a single [DocumentEdit](upgrade/DocumentEdit.cs) per changed path. Supply the bytes read and the bytes proposed. A missing file is distinct from an empty file. [IndexCshtmlMigrator](upgrade/v8Tov9/IndexMigration/IndexCshtmlMigrator.cs) checks every browser asset before retiring the index. File-based rules that must materialize intermediate changes use `context.Edits`.
- If a rule shares inputs, extend the existing document pass. [App settings](upgrade/v8Tov9/AppSettingsMigration.cs) combine decisions into one edit per file. [Layout transformations](upgrade/v8Tov9/LayoutMigrationWorkspace.cs) operate on parsed documents. [C# rules](upgrade/v8Tov9/CSharpMigrations.cs) share a scanner and compilation. [Legacy rules](upgrade/v8Tov9/RuleConfiguration/LegacyRuleInputs.cs) share configuration, handlers and model analysis.
- Use stable IDs independent of wording. Describe one action with one [finding](upgrade/UpgradeFinding.cs) and attach all relevant locations. Keep settings values, source fragments and child-process output out of durable data. Prefer a file location when a generated span cannot be mapped to an original line.
- Preserve evidence for unresolved decisions. Return a manual finding for work the developer must finish. Fail the rule if the candidate cannot be trusted. Failure stops dependent work. A prerequisite can also block application explicitly. Rules follow the same path for preview and apply.
- Test the resulting bytes, the finding and a second run. Include a conflicting destination and a partially resolved case. [Pipeline tests](upgrade-tests/MigrationPipelineTests.cs) illustrate composition. [Journal tests](upgrade-tests/ChangeJournalTests.cs) cover unexpected writes and stale inputs.

The v9 journal rejects changes outside the declared edits, including SDK output in unexpected locations. The older frontend-v4 and backend-v8 importers still use a tree comparison and their own return codes behind [the adapter](upgrade/UpgradeMigrations.cs).

## Progress, reports and the checkout

```sh
studioctl app upgrade v9 --dry-run
studioctl app upgrade report "Task settings"
studioctl app upgrade v9
studioctl app upgrade report --json
```

Preview reads the current files, including uncommitted edits, in a standalone app checkout. Apply plans again and normally requires a clean checkout. It stages only verified changes. With `--allow-dirty` the server leaves changes unstaged. A saved report cannot be applied as a patch.

The [stream reader](internal/studioctlserver/upgrade.go) expects a final result for v9. A slow reader may miss intermediate activity. A disconnect leaves completion uncertain. Preview uses its own endpoint so an older server cannot interpret preview as apply. Plain `app upgrade v9 --json` keeps the existing response shape. The richer report includes checks, source and candidate digests, findings and separate proposed, applied and staged states.

The CLI keeps [ten reports per checkout](internal/cmd/app/upgrade_history.go) under the studioctl home directory. `report --run ID` reopens a run offline. Locations refer to the source at analysis time. The CLI checks changed files and evidence hashes for drift. Some older rules still produce only free-form messages. Their outstanding actions are indexed by step, and `--verbose` shows the full diagnostics during the run.

## Verify a change

From `src/cli`, use `dotnet test upgrade-tests` for the engine, `dotnet test studioctl-server-tests` for the host and `dotnet test ../common/dotnet/Altinn.Studio.Common.AppEditing.Tests` for shared editing. `make test` covers the solution and Go race tests. `make lint` and `make dev-install` exercise linting and the packaged CLI. Test the installed binary on a disposable app with the required SDK. Compare the preview hashes with the applied bytes and the Git index. Check that reopening a report works with the server stopped.

For the opt-in [offline corpus test](upgrade-tests/OfflineUpgradeCorpusTests.cs), prepare a private UTF-8 file with one absolute app repository root per line. Use read-only snapshots and keep the manifest outside the repository.

```sh
STUDIOCTL_UPGRADE_CORPUS=/private/roots.txt dotnet test upgrade-tests \
  --filter FullyQualifiedName~OfflineUpgradeCorpusTests.LocalSnapshots \
  --logger 'console;verbosity=detailed'
```

The runner checks source integrity and edit ownership, then makes an independent copy of each completed or manual candidate and reruns the rules. It reports aggregate totals. It rejects repeated edits, a new failure, a clean result becoming manual, or a manual result becoming clean without intervention. It counts first-run failures and unsupported inputs separately. Inspect changes to those counts and add synthetic regressions for confirmed issues. A stable outcome alone cannot detect the loss of one action among several.

This mode skips project upgrades, package resolution and semantic analysis. Use [Fleet](../tools/altinn-fleet/README.md) on disposable copies with pinned tools for build comparisons. Keep app source, identifying results and diffs private.

## Operational limits

Run full upgrades only on trusted apps. Even preview can run SDK tools, consult package feeds and update caches. The working copy provides file isolation for migration edits. It does not sandbox processes. Ancestor configuration, references outside the checkout and custom build targets can behave differently. A restore or analysis check does not establish that the upgraded app builds.

The workspace needs space for a copy and time to hash inputs and outputs. It skips Git metadata and standard build folders and refuses symbolic links. Build and test the applied app before deploying it.
