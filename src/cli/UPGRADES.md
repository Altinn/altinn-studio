# How studioctl upgrades an app

An upgrade has three outputs with different lifetimes. Progress describes what is happening now. A plan contains the proposed edits and the reasons behind them. A receipt records which changes reached the checkout and the Git index. A later run may see completely different inputs, especially after a rule removes the file that prompted a manual check.

## Where the code runs

A hosted caller runs `studioctl` **inside its sandbox**, with a dedicated checkout. Even preview may execute service-owner or dependency code through MSBuild and restore. The caller owns checkout isolation, branch selection, commits and pushes. The process interface is `studioctl app upgrade v9 --json-stream`. The private working tree protects checkout contents from migration edits. It provides no isolation from code running in that process.

[studioctl-server](studioctl-server/Studioctl/AppUpgradeService.cs) controls preflight, publication and staging. The server owns [the upgrade code](studioctl-server/Upgrades). The CLI owns terminal output and local history. Tests can exercise the upgrade rules directly without running HTTP or Git.

| Where | Responsibility |
| --- | --- |
| [Common.Domain.App](../common/dotnet/Altinn.Studio.Common/src/Domain/App) | App conventions, facts, diagnostics and lossless operations on supplied documents. No filesystem, Roslyn or MSBuild. |
| [Planning](studioctl-server/Upgrades/Planning) | Describe rules, inputs, decisions and proposed replacements. Own the lifetime of a plan. |
| [Execution](studioctl-server/Upgrades/Execution) | Read the current files, run tools, check prerequisites and verify every claimed revision before publication. |
| [Migrations](studioctl-server/Upgrades/Migrations) | Decide which changes carry an app from one version to another. |
| [Reporting](studioctl-server/Upgrades/Reporting) | Capture progress, findings and verification checks for the server response. |
| [Common.AppTesting](../common/dotnet/Altinn.Studio.Common.AppTesting) | Supply repository fixtures to tests. The server never ships them. |

[AppPaths](../common/dotnet/Altinn.Studio.Common/src/Domain/App/AppPaths.cs) describes where a file belongs. [AppFilePath](../common/dotnet/Altinn.Studio.Common/src/Domain/App/AppFilePath.cs) identifies a file a source actually observed. A missing file under `App/` cannot redirect the upgrade to a sibling at the repository root. Use the observed path for evidence and replacements. Use a convention when reporting an expected file that is absent.

## Follow a task binding from source to report

Given `{"id":"model","taskId":"Task_1"}` in the metadata's `dataTypes` array, there are three different questions.

1. **What is declared?** [MetadataBindings](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Metadata/MetadataBindings.cs) reads text supplied by the caller. It retains the effective binding, repeated declarations and their original ranges. [DataTypeBinding.CheckV9](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Metadata/DataTypeBinding.cs) identifies the obsolete scalar. The [Roslyn adapter](../App/backend/src/Altinn.App.Analyzers/Deprecations/ApplicationMetadataAnalyzer.cs) reports `ALTINNAPP0603` at its value. The analyzer shares a selected source subset with the server and requires no editing library.
2. **What can be changed?** [TaskBindingPolicy](studioctl-server/Upgrades/Migrations/v8Tov9/TaskBindingPolicy.cs) selects a one-element list. If a list already includes the task, only the redundant scalar needs removal. When the list excludes it, the analyzer reports `ALTINNAPP0604` and the upgrade keeps both declarations for review. The same policy protects [PDF planning](studioctl-server/Upgrades/Migrations/v8Tov9/PdfServiceTaskMigration/PdfMetadataPlan.cs) from retiring flags while their task assignment is unresolved.
3. **What was verified?** [ApplyTaskIdEdits](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Metadata/Editing/MetadataTaskIds.cs) changes only declarations that can be rewritten without loss. [The migration](studioctl-server/Upgrades/Migrations/v8Tov9/DataTypeTaskIdsMigration.cs) reads the result again and checks the models and task bindings. Deleting the model would silence the diagnostic and fail verification. The journal checks later edits against that same requirement before writing any file in a batch.

`app.dataTypeTaskIds` links activity, findings and file owners. `metadata.convertTaskId` is a decision, with one evidence record per declaration. It carries the data type, task, applicable diagnostic ID and original half-open UTF-16 range excluding the BOM. The diagnostic describes the source against v9, independently of which analyzer the app currently references. `verified` describes a candidate. Each file has separate `applied` and `staged` receipts.

[AppFiles](studioctl-server/Upgrades/Execution/AppFiles.cs) belongs to one run. Layout conversion, task binding and PDF planning reuse one parsed [metadata revision](studioctl-server/Upgrades/Planning/MetadataRevision.cs) while the bytes match. Each read checks content because an earlier rule or an external tool may have changed it. File size and timestamps are insufficient. A rule that holds an older revision retains its original evidence. The journal rejects a stale edit.

## Follow a layout mapping through the code

Suppose one layout set is used by two tasks. Both need their own settings in v9. The original mapping is the only evidence linking them.

1. The [task binding reader](../common/dotnet/Altinn.Studio.Common/src/Domain/App/TaskBindingReader.cs) describes the process and the declared data types. A duplicate declaration remains visible to callers.
2. [LayoutSetMigration.Plan](studioctl-server/Upgrades/Migrations/v8Tov9/LayoutSetsMigration/LayoutSetMigration.cs) takes those facts and a collection of UI files. It computes both copies, checks for collisions and uses [TaskSettings](../common/dotnet/Altinn.Studio.Common/src/Domain/App/TaskSettings.cs) to edit the relevant settings while preserving unrelated bytes. An ambiguous binding produces a finding. The rule keeps inputs that a developer still needs. Gateway and PDF rules use the same reader for task settings, including mixed-case declarations.
3. [LayoutMigrations](studioctl-server/Upgrades/Migrations/v8Tov9/LayoutMigrations.cs) orders the conversion after every consumer of the old mapping. The rule ID `layouts.tasks` connects its progress, diagnostics, findings and file changes.
4. The [pipeline](studioctl-server/Upgrades/Execution/MigrationPipeline.cs) runs rules against a private tree. The [journal](studioctl-server/Upgrades/Execution/ChangeJournal.cs) checks each input revision and records the owners of each change. The [engine](studioctl-server/Upgrades/Planning/UpgradeEngine.cs) verifies the final tree and returns a [plan](studioctl-server/Upgrades/Planning/UpgradePlan.cs).
5. The [host](studioctl-server/Studioctl/AppUpgradeService.cs) decides whether to apply it. The [CLI](internal/cmd/app_upgrade.go) displays progress and saves the structured result. The [in-memory tests](studioctl-server-upgrades-tests/v8Tov9/LayoutSetMigrationTests.cs) exercise the mapping itself. The [engine tests](studioctl-server-upgrades-tests/UpgradeEngineTests.cs) cover the same decision in a private checkout.

```text
App files ──► snapshot ──► private working tree ──► verified plan
                  │              ▲       │               ├── dispose for preview
                  │         typed facts  │               └── apply once ──► written paths
                  │                      ▼                                      │
                  └──────────────► ordered rules                        host may stage
                                         │                                      │
                              activities and findings ──────────────► run report
```

## Recovery and publication

[The ordered pipeline](studioctl-server/Upgrades/Execution/MigrationPipeline.cs) validates rule IDs and prerequisite order. A known failure to resolve packages withholds publication. The pipeline first checks the private tree against its journal. Independent source checks can continue. A dependent rule can supply `AnalyzeIfBlocked`. This callback receives the current files and a cancellation token. It can only return findings and cannot claim a verified change. Checks identify the original blocker in `blockedBy` and list affected rule IDs in `blockedRules`. An unexpected exception, a failed verification or an unowned change stops the run.

A known v8 version in a shared package pin can be enough to identify an app without being safe to edit. That case yields `project.uneditableVersion` and leaves the checkout alone. A manual finding confined to one task can coexist with verified edits elsewhere. Check the outcome, coverage and receipts separately.

The engine revalidates the complete source snapshot by default. The local server applies immediately with `UpgradeValidation.Destinations` so unrelated edits can coexist. Both modes check the whole write set before touching the first destination, check again per file and install replacements before deletions. Each replacement is atomic. Cancellation or an I/O error can still interrupt a multi-file application. `AppliedPaths` records completed writes even if an observer throws. Inspect the checkout and plan again before retrying.

## Add a migration

Start with the smallest transformation that can make one decision. Put pure facts, checks and document operations together in [Domain/App](../common/dotnet/Altinn.Studio.Common/src/Domain/App). Keep version transitions in [the v9 rules](studioctl-server/Upgrades/Migrations/v8Tov9) and wording in [the client](internal/cmd/app/upgrade_findings.go). The [common app description](../common/dotnet/Altinn.Studio.Common/src/Domain/App) is read for the source and candidate. A resolved library version alone cannot tell a rule which package declaration is safe to edit.

[The v9 entry point](studioctl-server/Upgrades/Migrations/v8Tov9/V8Tov9Upgrade.cs) shows the order. Bind C# against the original dependencies before replacing them. Resolve the target packages before using their version. Convert conditional rendering and calculations before retiring legacy rule files. Simplify generated C# names only after checking the target configurations.

Use `Migration.Define` for both synchronous and asynchronous rules. The callback determines the overload. [AppMigrations](studioctl-server/Upgrades/Migrations/v8Tov9/AppMigrations.cs) declares the binding rule with its source-only fallback.

```csharp
yield return Migration.Define(
    "app.dataTypeTaskIds",
    "Data type taskIds",
    "No data type has a taskId",
    async context => DataTypeTaskIdsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken))
) with
{
    AnalyzeIfBlocked = async (files, token) =>
        DataTypeTaskIdsMigration.Plan(await files.ReadMetadata(token), canEdit: false).Findings,
};
```

The name and unchanged text serve existing progress and legacy step output. New decisions use `UpgradeFinding.Decision` with a stable code, action ID, severity, disposition and typed evidence. Test the CLI rendering and the serialized contract together.

- Return a [MigrationResult](studioctl-server/Upgrades/Planning/MigrationResult.cs) with a single [DocumentEdit](studioctl-server/Upgrades/Planning/DocumentEdit.cs) per changed path. Supply the bytes read and the bytes proposed. A missing file is distinct from an empty file. [IndexCshtmlMigrator](studioctl-server/Upgrades/Migrations/v8Tov9/IndexMigration/IndexCshtmlMigrator.cs) checks every browser asset before retiring the index. File-based rules that must materialize intermediate changes use `context.Edits`.
- If a rule shares inputs, extend the existing document pass. [App settings](studioctl-server/Upgrades/Migrations/v8Tov9/AppSettingsMigration.cs) combine decisions into one edit per file. [Layout transformations](studioctl-server/Upgrades/Migrations/v8Tov9/LayoutMigrationWorkspace.cs) operate on parsed documents. [C# rules](studioctl-server/Upgrades/Migrations/v8Tov9/CSharpMigrations.cs) share a scanner and compilation. [Legacy rules](studioctl-server/Upgrades/Migrations/v8Tov9/RuleConfiguration/LegacyRuleInputs.cs) share configuration, handlers and model analysis.
- Use stable IDs independent of wording. Describe one action with one [finding](studioctl-server/Upgrades/Reporting/UpgradeFinding.cs) and attach all relevant locations. Keep settings values, source fragments and child-process output out of durable data. Prefer a file location when a generated span cannot be mapped to an original line.
- Preserve evidence for unresolved decisions. Return a manual finding for work the developer must finish. Use `MigrationResult.Unavailable` when a known input cannot be acquired before any writes. The journal must confirm the working tree is intact before independent rules continue. Fail the rule if the candidate cannot be trusted. Neither failure can carry an edit batch. Rules follow the same path for preview and apply.
- Test the resulting bytes, the finding and a second run. Include a conflicting destination and a partially resolved case. [Pipeline tests](studioctl-server-upgrades-tests/MigrationPipelineTests.cs) illustrate composition. [Journal tests](studioctl-server-upgrades-tests/ChangeJournalTests.cs) cover unexpected writes and stale inputs.

The v9 journal rejects changes outside the declared edits, including SDK output in unexpected locations. The older frontend-v4 and backend-v8 importers still use a tree comparison and their own return codes behind [the adapter](studioctl-server/Upgrades/Migrations/UpgradeMigrations.cs).

## Progress, reports and the checkout

```sh
studioctl app upgrade v9 --dry-run
studioctl app upgrade report metadata
studioctl app upgrade v9 --dry-run --json-stream
studioctl app upgrade v9
studioctl app upgrade report --json
```

Preview reads the current files, including uncommitted edits, in a standalone app checkout. Apply plans again and normally requires a clean checkout. It stages only verified changes. With `--allow-dirty` the server leaves changes unstaged. A saved report cannot be applied as a patch.

The [stream reader](internal/studioctlserver/upgrade.go) expects a final result for v9. A slow reader may miss intermediate activity. A disconnect leaves completion uncertain. Preview uses its own endpoint so an older server cannot interpret preview as apply. Plain `app upgrade v9 --json` keeps the existing response shape. The richer report includes checks, source and candidate digests, findings and separate proposed, applied and staged states.

Use `--json-stream` for a v9 preview or apply. Each stdout line is a JSON object with `schemaVersion`, `type` and `runId`. Version 1 emits zero or more progress frames with increasing `sequence`, `phase`, `activity` and optional `ruleId`. A single result frame carries `report`, the same object available from `report --json` for saved runs. Read it even on a nonzero exit. Interrupted streams without a result leave completion unknown. Inspect the checkout before retrying an apply.

A refused run can report a failed preflight check such as `checkout.dirty` or `sdk.unavailable` without disclosing raw tool output or replacing the last saved run. The stream excludes free-form diagnostics. Older rules may supply only a `legacy.manual` or `legacy.error` entry with the step name. Keep access to a verbose run on the original inputs when those details matter.

The CLI keeps [ten reports per checkout](internal/cmd/app/upgrade_history.go) under the studioctl home directory. `report --run ID` reopens a run offline. Locations refer to the source at analysis time. The CLI checks changed files and evidence hashes for drift. Some older rules still produce only free-form messages. Their outstanding actions are indexed by step, and `--verbose` shows the full diagnostics during the run.

## Verify a change

[TestApp](../common/dotnet/Altinn.Studio.Common.AppTesting/TestApp.cs) supplies immutable repository files. Use `Empty()` for incomplete apps, `MinimalV8()` for project tests and `FromTemplate` with caller-supplied files for a template case. [Shared binding fixtures](../common/dotnet/Altinn.Studio.Common.AppTesting/TaskBindingApps.cs) feed the domain, Roslyn and the upgrade through small adapters. The [server test](studioctl-server-tests/Upgrade/MetadataUpgradeTests.cs) compares preview evidence and staged bytes.

From `src/cli`, use `dotnet test studioctl-server-upgrades-tests` for the engine, `dotnet test studioctl-server-tests` for the host and both `dotnet test ../common/dotnet/Altinn.Studio.Common.Tests` and `dotnet test ../common/dotnet/Altinn.Studio.Common.NetStandard.Tests` for the shared domain. `make test` covers the solution and Go race tests. `make lint` and `make dev-install` exercise linting and the packaged CLI. Test the installed binary on a disposable app with the required SDK. Compare the preview hashes with the applied bytes and the Git index. Check that reopening a report works with the server stopped.

For the opt-in [offline corpus test](studioctl-server-upgrades-tests/OfflineUpgradeCorpusTests.cs), prepare a private UTF-8 file with one absolute app repository root per line. Use read-only snapshots and keep the manifest outside the repository.

```sh
STUDIOCTL_UPGRADE_CORPUS=/private/roots.txt dotnet test studioctl-server-upgrades-tests \
  --filter FullyQualifiedName~OfflineUpgradeCorpusTests.LocalSnapshots \
  --logger 'console;verbosity=detailed'
```

The runner checks source integrity and edit ownership, then makes an independent copy of each completed or manual candidate and reruns the rules. It reports aggregate totals. It rejects repeated edits, a new failure, a clean result becoming manual, or a manual result becoming clean without intervention. It counts first-run failures and unsupported inputs separately. Inspect changes to those counts and add synthetic regressions for confirmed issues. For structured manual actions it compares rule, action, subject and affected declarations including multiplicity. Locations may shift after an edit. This catches a lost action even if other work still requires review.

This mode skips project upgrades, package resolution and semantic analysis. Use [Fleet](../tools/altinn-fleet/README.md) on disposable copies with pinned tools for build comparisons. Keep app source, identifying results and diffs private.

## Operational limits

Run full upgrades only on trusted apps. Even preview can run SDK tools, consult package feeds and update caches. The working copy provides file isolation for migration edits. It does not sandbox processes. Ancestor configuration, references outside the checkout and custom build targets can behave differently. A restore or analysis check does not establish that the upgraded app builds.

The workspace needs space for a copy and time to hash inputs and outputs. It skips Git metadata and standard build folders and refuses symbolic links. Build and test the applied app before deploying it.
