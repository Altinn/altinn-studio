# How studioctl upgrades an app

Run `studioctl app upgrade v9` in an app checkout. By default the command requires a clean Git tree and stages its changes. With `--allow-dirty` it reads the working files and leaves changes unstaged. The existing `--json` response contains the result and the ordered steps. The command makes no commits or pushes.

**Run untrusted apps inside a sandbox.** Restore, MSBuild, analyzers and dependencies can execute code. A hosted caller needs its own sandbox and checkout, including for planning. It owns the branch and any subsequent commit or push. The upgrade's temporary directory protects the checkout from migration edits. It cannot isolate code running in the process.

## Review the design

Start with [one task binding](#a-task-binding). Follow it through the [executable example](studioctl-server-tests/Upgrade/MetadataUpgradeTests.cs), then read the [entry point](studioctl-server/Upgrade/Migrations/v8Tov9/V8Tov9Upgrade.cs) and the [execution tests](studioctl-server-tests/Upgrade/UpgradeExecutionTests.cs). Three questions drive the design.

1. Can a caller ask what a document means in two library versions without running an upgrade?
2. Can a rule propose an edit or explain a problem without taking responsibility for writing the checkout?
3. Can a consumer distinguish what the engine proposed, what reached disk and what reached Git, even if it missed progress?

The server owns execution. The CLI still uses its buffered response. Preview, streaming over the wire and persisted reports will each define an explicit contract when needed.

## Who owns what

| Component                                                             | Responsibility                                                                                                                                                                                                                                                                                                                     |
| --------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [Domain/App](../common/dotnet/Altinn.Studio.Common/src/Domain/App)    | Pure read-side model of app files and cross-document relationships without file access, Roslyn or MSBuild.                                                                                                                                                                                                                         |
| [Common.AppTesting](../common/dotnet/Altinn.Studio.Common.AppTesting) | Supply immutable app fixtures for tests.                                                                                                                                                                                                                                                                                           |
| [Upgrade](studioctl-server/Upgrade)                                   | Host orchestration: [AppUpgradeService](studioctl-server/Upgrade/AppUpgradeService.cs), [AppUpgradeResult](studioctl-server/Upgrade/AppUpgradeResult.cs) and [GitOperations](studioctl-server/Upgrade/GitOperations.cs).                                                                                                           |
| [Upgrade/Engine](studioctl-server/Upgrade/Engine)                     | Isolated [UpgradeWorkspace](studioctl-server/Upgrade/Engine/UpgradeWorkspace.cs), live [UpgradeApp](studioctl-server/Upgrade/Engine/UpgradeApp.cs), [MigrationPipeline](studioctl-server/Upgrade/Engine/MigrationPipeline.cs), single-use [UpgradePlan](studioctl-server/Upgrade/Engine/UpgradePlan.cs), findings and SDK helpers. |
| [Upgrade/Migrations](studioctl-server/Upgrade/Migrations)             | Version-specific transitions, including v8→v9 surgical JSON editors.                                                                                                                                                                                                                                                               |
| [Endpoints](studioctl-server/Studioctl/Endpoints.cs)                  | Project steps and co-located finding messages directly onto the existing [CLI](internal/cmd/app.go) response.                                                                                                                                                                                                                      |

A forms app has several independent versions. Its backend library determines how the app interprets metadata. Its frontend and deployment contract answer different questions. Common owns the read-side rules for each supported library major. The server owns the transition between majors, surgical document edits and SDK dependencies. [UpgradeMigrations.For](studioctl-server/Upgrade/Migrations/UpgradeMigrations.cs) selects one migration family. A new target supplies its prerequisites, rule order, final checks and interpretation of the resulting project version. For example, [v9](studioctl-server/Upgrade/Migrations/v8Tov9/V8Tov9Upgrade.cs) checks SDK selection before copying the checkout and verifies the package references after the last edit.

[AppPaths](../common/dotnet/Altinn.Studio.Common/src/Domain/App/AppPaths.cs) defines where a file belongs. [AppPath](../common/dotnet/Altinn.Studio.Common/src/Domain/App/AppPath.cs) represents a validated canonical POSIX path inside an app; `WorkspaceEdit` and `UpgradeEvidence` carry `AppPath` values directly while [UpgradeApp](studioctl-server/Upgrade/Engine/UpgradeApp.cs) owns OS path resolution and case-sensitivity policy. Use observed file paths for edits and evidence. A missing file under `App/` must never redirect an edit to a similarly named file at the repository root.

[TextContent](../common/dotnet/Altinn.Studio.Common/src/Domain/App/TextContent.cs) and [TextFormat](../common/dotnet/Altinn.Studio.Common/src/Domain/App/TextFormat.cs) keep strict UTF-8 text verbatim without silently rewriting line endings or BOMs on read, with explicit formatting transforms (`WithLineEnding`, `WithBom`, `WithFormat`) and formatting-aware equality (`TextComparisonOptions`). In the upgrade engine, [TextFile](studioctl-server/Upgrade/Engine/TextFile.cs) pairs an `AppFile` with its decoded `TextContent` without copying bytes: surgical edits (`ReplaceVerbatim`) leave untouched line endings alone, whole-document re-serializers (`ReplacePreservingFormat`, `ReplaceJson`) explicitly re-apply the file's original BOM, dominant line ending and trailing newline, and newly created text files emit UTF-8 without BOM and LF (`TextFormat.Default`). [UpgradeJson](studioctl-server/Upgrade/Engine/UpgradeJson.cs), [RawTextBytes](studioctl-server/Upgrade/Engine/RawTextBytes.cs) and [XmlText](studioctl-server/Upgrade/Engine/XmlText.cs) pin LF newlines and isolate raw-byte/legacy-encoding operations. [BannedSymbols.txt](studioctl-server/BannedSymbols.txt) enforces these path, encoding and newline boundaries across `v8Tov9` at build time (`RS0030`).

## Read a forms app before changing it

A project reference, its possible versions, the version restored by the SDK and a place that can safely be edited are separate facts. A reference to `8.*` establishes a major but leaves the patch open. The range `[8.0,10.0)` admits two majors. Its lower bound alone cannot tell us which rules apply. A frontend from an older app can tell Fleet about the generation even when the repository has no readable package reference.

The domain distinguishes v7, v8 and v9 when the evidence establishes a major. Preserve uncertainty, contradictory evidence and unsupported versions. A later library may change an existing property again. A v9 project can still contain v8 configuration after an interrupted upgrade.

Read each forms document once per revision. Keep the declaration, its location and any repetitions. Share that representation across versions. Give each major its own interpretation where the meaning changes. The migration can then check that the target preserves what the source meant.

[ProjectChecks](studioctl-server/Upgrade/Migrations/v8Tov9/ProjectChecks.cs) decides which declarations this editor can change. Common may resolve a property from an imported file even when the editor cannot safely change the reference.

The package editor preserves the spelling of the MSBuild `Version` attribute. When several dependency paths require different versions, restore repair uses the highest reported floor and preserves higher pins. Before publication the engine reads the resulting declarations from the candidate snapshot. If a direct API or Core reference disappeared, fell below its previous pin or the selected floor, or moved to a different major, the plan cannot be applied. [Project checks and tests](studioctl-server-tests/Upgrade/v8Tov9/ProjectChecksTests.cs) exercise this independently of restore.

[Schema planning](studioctl-server/Upgrade/Migrations/v8Tov9/SchemaRefMigration.cs) uses [RestoredApi](studioctl-server/Upgrade/Migrations/v8Tov9/RestoredApi.cs). The assets must belong to this project and agree on the API package across targets, within the selected major and at or above its floor. Missing or inconclusive evidence leaves the schema references alone and explains why.

## Follow a change

### A task binding

Suppose a data type declares `{"id":"model","taskId":"Task_1"}`.

1. [FormsApplicationMetadata](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/Metadata/FormsApplicationMetadata.cs) retains declarations and value positions. The [v8 view](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V8/V8TaskBinding.cs) reads the scalar. The [v9 view](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V9/V9TaskBinding.cs) reads only the list.
2. [TaskBindingPolicy](studioctl-server/Upgrade/Migrations/v8Tov9/TaskBindingPolicy.cs) returns a `TaskBindingAction` enum value. `ConvertTaskId` proposes a one-element list and emits finding `metadata.convertTaskId`. If a list already includes the task, the scalar is redundant. If the list excludes it, keep both declarations for review. [PDF planning](studioctl-server/Upgrade/Migrations/v8Tov9/PdfServiceTaskMigration/PdfMetadataPlan.cs) observes the same conflict before removing flags.
3. [MetadataEditor](studioctl-server/Upgrade/Migrations/v8Tov9/MetadataEditor.cs) performs surgical JSON edits on the document. [The rule](studioctl-server/Upgrade/Migrations/v8Tov9/DataTypeTaskIdsMigration.cs) checks the resulting model and task assignments. Deleting the model would silence the diagnostic and fail verification. Later edits must satisfy the same check.

`app.dataTypeTaskIds` connects progress, findings and changed files.

### A shared layout and a PDF

[V8LayoutSets](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V8/V8LayoutSets.cs) describes the mappings in `layout-sets.json`. Data processor generation, task-folder conversion, service pages and PDF planning all use this representation. [LayoutMigrations](studioctl-server/Upgrade/Migrations/v8Tov9/LayoutMigrations.cs) shares the captured legacy inputs between consumers. Page conversion and calculation planning each return their proposal and the layout sets they still need. Cleanup needs both answers, including an explicit empty answer. It can retire a set only if neither consumer needs it. The [layout tests](studioctl-server-tests/Upgrade/v8Tov9/V8Tov9LayoutPipelineTests.cs) cover two consumers retaining different sets. [LayoutSetMigration](studioctl-server/Upgrade/Migrations/v8Tov9/LayoutSetsMigration/LayoutSetMigration.cs) computes task copies and checks collisions.

An interrupted upgrade can have both a v8 mapping and v9 task folders. [TaskUiSettings](studioctl-server/Upgrade/Migrations/v8Tov9/TaskUiSettings.cs) knows when to consult the retained mapping. [V9TaskSettingsEdit](studioctl-server/Upgrade/Migrations/v8Tov9/V9TaskSettingsEdit.cs) and [v9 model binding checks](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V9/V9UiBindings.cs) validate and update task settings losslessly.

For example, one layout set might have a complete data model and a custom PDF while another lacks a binding. The PDF rule can use the first task folder if the same layout checks confirm that its settings and files already match the expected conversion. It keeps the old page and settings so that both copies still agree on the next run. A missing page or a conflicting edit in the task folder blocks that conversion. See [the partial conversion tests](studioctl-server-tests/Upgrade/v8Tov9/PdfServiceTaskMigratorTests.cs).

### A field used by two rules

[LayoutBinding](studioctl-server/Upgrade/Migrations/v8Tov9/RuleConfiguration/LayoutBinding.cs) describes every control bound to a field, including repeated declarations and model-qualified references. Inline and file-backed lists use the same [option values](studioctl-server/Upgrade/Migrations/v8Tov9/RuleConfiguration/LayoutOptionSource.cs). It keeps the spelling, query parameters and malformed entries visible, and the rule reader resolves option files.

[Conditional rendering](studioctl-server/Upgrade/Migrations/v8Tov9/RuleConfiguration/ConditionalRenderingRules/ConditionalRuleInputMetadata.cs) reads the original page text held by the layout workspace. [Calculations](studioctl-server/Upgrade/Migrations/v8Tov9/RuleConfiguration/CalculationExpressions/CalculationInputOptions.cs) read the accepted pages after layout changes. Each step owns a [reader](studioctl-server/Upgrade/Migrations/v8Tov9/RuleConfiguration/RuleLayoutReader.cs) that reuses option files within that step. [These tests](studioctl-server-tests/Upgrade/v8Tov9/RuleLayoutReaderTests.cs) exercise both revisions.

### A removed C# API

[CSharpMigrations](studioctl-server/Upgrade/Migrations/v8Tov9/CSharpMigrations.cs) binds the source against the app's original dependencies before replacing them. [The scanner](studioctl-server/Upgrade/Migrations/v8Tov9/CSharpApiMigration/CSharpSourceScanner.cs) keeps the bytes it parsed. If a rewrite removes two imports, a usage on line 5 may now appear on line 3. [API matches](studioctl-server/Upgrade/Migrations/v8Tov9/CSharpApiMigration/CSharpSyntaxQueries.cs) preserve line 5 for source evidence and report line 3 in the edited file.

On a v9 rerun the v8 compilation is unavailable. A syntax-only detector still needs to find outstanding work in the edited code. For example, both `settings.FooterFileName` and `settings?.FooterFileName` refer to a removed setting. Test both the original symbol and the syntax the user will see on retry.

## Add a rule

Adding a new v9 migration touches only **the migration file, its test, and one registration line**. There is no central presentation switch, no finding detail subclass and no change to `UpgradeEvidence`.

Put reusable read-side app facts in Common. Put the transition in the appropriate [v9 rule family](studioctl-server/Upgrade/Migrations/v8Tov9). For example, [AppMigrations](studioctl-server/Upgrade/Migrations/v8Tov9/AppMigrations.cs) registers the binding rule with its display name, clean message and read-only fallback:

```csharp
yield return Migration.Define(
    "app.dataTypeTaskIds",
    "Data type taskIds",
    async context => DataTypeTaskIdsMigration.Plan(await context.App.Read(AppPaths.Metadata, context.CancellationToken)),
    "No data type has a taskId"
) with
{
    AnalyzeIfBlocked = async (app, token) =>
        DataTypeTaskIdsMigration.Plan(await app.Read(AppPaths.Metadata, token), canEdit: false).Findings,
};
```

- Return a [MigrationResult](studioctl-server/Upgrade/Engine/MigrationResult.cs) with a [WorkspaceEdit](studioctl-server/Upgrade/Engine/WorkspaceEdit.cs) for each changed file or empty directory. Read workspace files through `context.App.Read(...)`, decode strictly with `TryAsText(out var doc)` and call `doc.ReplaceVerbatim(...)`, `doc.ReplacePreservingFormat(...)`, `doc.ReplaceJson(...)`, `doc.Replace(TextContent)`, `doc.Delete()` or `context.App.CreateText(...)` so expected bytes, path checks, BOM and line endings stay explicit. Absence differs from an empty file.
- Compose helpers before returning. A rule can use a local [MigrationResultBuilder](studioctl-server/Upgrade/Engine/MigrationResult.cs) for findings and edits (including `WorkspaceEdit.DeleteDirectory` when an emptied folder should be removed). Multiple changes to a single document produce one replacement against the original bytes. See [project edits](studioctl-server/Upgrade/Migrations/ProjectFile/ProjectFileRewriter.cs) and [C# source edits](studioctl-server/Upgrade/Migrations/v8Tov9/CSharpApiMigration/CSharpSourceScanner.cs).
- Use `Migration.Check` for an independent read-only inspection. Set `AllowsIntermediateWrites = true` only when the SDK must observe intermediate revisions on disk via `context.Flush(...)`, such as retrying restore after a package repair.
- Emit a flat [UpgradeFinding](studioctl-server/Upgrade/Engine/UpgradeFinding.cs) with a stable camelCase `topic.action` code, kind, co-located message and repository-relative `UpgradeEvidence(Path, Line, Symbol)`.
- Declare the prerequisite that actually supplies the input. A missing target version prevents application. Independent checks can continue if the workspace is intact. Unexpected failures stop execution.
- For JSON rewrites prefer a targeted edit to the source document. When serialization is necessary, [JSON formatting](studioctl-server/Upgrade/Engine/JsonFormatting.cs) can reuse spacing between matching keys and elements.
- Test the proposed bytes, a conflicting destination, a second run and the existing JSON projection. See the [pipeline tests](studioctl-server-tests/Upgrade/MigrationPipelineTests.cs) and [workspace tests](studioctl-server-tests/Upgrade/UpgradeWorkspaceTests.cs).

## Progress and failures

[MigrationPipeline](studioctl-server/Upgrade/Engine/MigrationPipeline.cs) validates unique IDs and prerequisite order before each batch. It runs the rules sequentially. `Requires` adds prerequisites. A rule can depend on earlier batches. The caller can choose project upgrade, local Studio references or a file-only run. All three use the same pipeline and workspace.

| Situation                            | Work the engine can still do                                                                                                                           |
| ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------ |
| A rule needs manual work             | Carry the decision forward. Independent verified changes can proceed. A rule marked `RequiredForApplication` withholds the proposal.                   |
| A prerequisite is missing            | Propagate the original causes. Run an optional `AnalyzeIfBlocked` inspection without edits. Its findings and the blocked edit remain visible together. |
| A required tool input is unavailable | Withhold publication. Continue independent checks without applying any edits.                                                                          |
| A rule fails unexpectedly            | Stop executing rules. Skip the remaining registered work.                                                                                              |
| The caller cancels                   | Propagate cancellation and dispose of the workspace. Publication can have already written files.                                                       |

[UpgradeReport](studioctl-server/Upgrade/Engine/UpgradeReport.cs) emits live `Started` events and retains one terminal [progress](studioctl-server/Upgrade/Engine/UpgradeProgress.cs) event per stage or rule even without a listener. Each completed rule carries an immutable [step](studioctl-server/Upgrade/Engine/UpgradeStep.cs). The same rule ID connects decisions, progress and file ownership. Rendering never determines whether a rule succeeded.

## Publication

[UpgradeEngine](studioctl-server/Upgrade/Engine/UpgradeEngine.cs) creates a private tree from the working files. [UpgradeWorkspace](studioctl-server/Upgrade/Engine/UpgradeWorkspace.cs) checks ownership and expected input revisions. By default the final tree must match its tracked edits, including after tools run. Unexpected writes outside excluded build directories invalidate the proposal. Disposing an unapplied [plan](studioctl-server/Upgrade/Engine/UpgradePlan.cs) discards it.

The [older commands](studioctl-server/Upgrade/Migrations/UpgradeMigrations.cs) run their existing importers inside the same private tree. Only the legacy adapter infers file changes by comparing snapshots. The frontend importer also declares the folder it may move. The plan records only folders that actually disappeared, and publication preserves any new children.

The [plan](studioctl-server/Upgrade/Engine/UpgradePlan.cs) carries the verified findings and proposed edits, and only the plan can publish the working copy. [AppUpgradeResult](studioctl-server/Upgrade/AppUpgradeResult.cs) snapshots those findings, changes, staged paths and host outcome directly. If Git staging fails, the caller can still see that planning succeeded and which files reached disk.

Publication checks write permissions across the write set before the first write. Replacements are installed atomically before deleting retired inputs. Only explicitly deleted, still-empty directories are removed. With automatic staging the host checks new paths against Git's ignore rules before applying any change. `--allow-dirty` skips automatic staging and that check.

## Verify a change

Use [TestApp](../common/dotnet/Altinn.Studio.Common.AppTesting/TestApp.cs) with `Empty()` for incomplete repositories and `MinimalV8()` for projects. [Shared binding cases](../common/dotnet/Altinn.Studio.Common.AppTesting/TaskBindingApps.cs) exercise the domain and the server. From `src/cli` the following synthetic test checks the public response with one safe binding and one conflict:

```sh
dotnet test studioctl-server-tests --filter FullyQualifiedName~BufferedResponseKeepsTheExistingShape
```

Run `make test`, `make lint`, `make dev-install` and both Common test projects before review. For private snapshots, put one absolute repository root per line in a UTF-8 file outside the checkout:

```sh
STUDIOCTL_UPGRADE_CORPUS=/private/roots.txt dotnet test studioctl-server-tests \
  --filter FullyQualifiedName~OfflineUpgradeCorpusTests.LocalSnapshots \
  --logger 'console;verbosity=detailed'
```

The [file-only test](studioctl-server-tests/Upgrade/OfflineUpgradeCorpusTests.cs) checks ownership, input integrity and repeatability, including outstanding manual actions. It skips project targeting, semantic compilation and restore.
