# How studioctl upgrades an app

Run `studioctl app upgrade v9` in an app checkout. By default the command requires a clean Git tree and stages its changes. With `--allow-dirty` it reads the working files and leaves changes unstaged. The existing `--json` response contains the result and the ordered steps. The command makes no commits or pushes.

**Run untrusted apps inside a sandbox.** Restore, MSBuild, analyzers and dependencies can execute code. A hosted caller needs its own sandbox and checkout, including for planning. It owns the branch and any subsequent commit or push. The upgrade's temporary directory protects the checkout from migration edits. It cannot isolate code running in the process.

## Review the design

Start with [one task binding](#a-task-binding). Follow it through the [executable example](studioctl-server-tests/Upgrade/MetadataUpgradeTests.cs), then read the [entry point](studioctl-server/Upgrades/Migrations/v8Tov9/V8Tov9Upgrade.cs) and the [execution tests](studioctl-server-tests/Upgrade/UpgradeExecutionTests.cs). Three questions drive the design.

1. Can a caller ask what a document means in two library versions without running an upgrade?
2. Can a rule propose an edit or explain a problem without taking responsibility for writing the checkout?
3. Can a consumer distinguish what the engine proposed, what reached disk and what reached Git, even if it missed progress?

The server still owns execution. A hosted client can eventually consume the same decisions through a sandboxed command. The current CLI still uses its buffered response. Preview, streaming over the wire and a persisted report each need an explicit public contract.

## Who owns what

| Component | Responsibility |
| --- | --- |
| [Domain/App](../common/dotnet/Altinn.Studio.Common/src/Domain/App) | Describe the supplied files, check relationships and edit documents without file access, Roslyn or MSBuild. |
| [Common.AppTesting](../common/dotnet/Altinn.Studio.Common.AppTesting) | Supply immutable app fixtures for tests. |
| [Planning](studioctl-server/Upgrades/Planning) | Define a rule and its inputs, findings, edit proposals and checks. Manage the lifetime of a plan. |
| [Execution](studioctl-server/Upgrades/Execution) | Read files, run tools, check prerequisites, verify changes and publish them. |
| [Migrations](studioctl-server/Upgrades/Migrations) | Decide which changes take an app from one version to another. |
| [Reporting](studioctl-server/Upgrades/Reporting) | Record activities, decisions, evidence and checks. |
| [AppUpgradeService](studioctl-server/Studioctl/AppUpgradeService.cs) | Check the checkout, request a plan, apply it once and stage verified paths. |
| [UpgradePresentation](studioctl-server/Studioctl/UpgradePresentation.cs) | Project internal decisions onto the existing [CLI](internal/cmd/app.go) response. |

A forms app has several independent versions. Its backend library determines how the app interprets metadata. Its frontend and deployment contract answer different questions. Common owns the rules for each supported library major. The server owns the transition between majors and the SDK dependencies. [UpgradeMigrations.For](studioctl-server/Upgrades/Migrations/UpgradeMigrations.cs) selects one migration family. A new target supplies its prerequisites, rule order, final checks and interpretation of the resulting project version. For example, [v9](studioctl-server/Upgrades/Migrations/v8Tov9/V8Tov9Upgrade.cs) checks SDK selection before copying the checkout and verifies the package references after the last edit.

[AppPaths](../common/dotnet/Altinn.Studio.Common/src/Domain/App/AppPaths.cs) defines where a file belongs. [AppFilePath](../common/dotnet/Altinn.Studio.Common/src/Domain/App/AppFilePath.cs) describes an observed file. Use the latter for edits and evidence. A missing file under `App/` must never redirect an edit to a similarly named file at the repository root.

## Read a forms app before changing it

A project reference, its possible versions, the version restored by the SDK and a place that can safely be edited are separate facts. A reference to `8.*` establishes a major but leaves the patch open. The range `[8.0,10.0)` admits two majors. Its lower bound alone cannot tell us which rules apply. A frontend from an older app can tell Fleet about the generation even when the repository has no readable package reference.

The domain distinguishes v7, v8 and v9 when the evidence establishes a major. Preserve uncertainty, contradictory evidence and unsupported versions. A later library may change an existing property again. A v9 project can still contain v8 configuration after an interrupted upgrade.

Read each forms document once per revision. Keep the declaration, its location and any repetitions. Share that representation across versions. Give each major its own interpretation where the meaning changes. The migration can then check that the target preserves what the source meant. This works for a single document supplied by an analyzer and for a full app checkout.

[ProjectChecks](studioctl-server/Upgrades/Migrations/v8Tov9/ProjectChecks.cs) decides which declarations this editor can change. Common may resolve a property from an imported file even when the editor cannot safely change the reference. [UpgradeLibrary](studioctl-server/Upgrades/Reporting/UpgradeLibrary.cs) carries the source declaration, selected package floor and restored API version separately. The candidate declaration is also available on the assessment. For example, a restore can succeed without proving a version for a project reference.

The package editor preserves the spelling of the MSBuild `Version` attribute. When several dependency paths require different versions, restore repair uses the highest reported floor and preserves higher pins. Before publication the engine reads the resulting declarations from the candidate snapshot. If a direct API or Core reference disappeared, fell below its previous pin or the selected floor, or moved to a different major, the plan cannot be applied. [Project checks and tests](studioctl-server-tests/Upgrade/v8Tov9/ProjectChecksTests.cs) exercise this independently of restore.

[Schema planning](studioctl-server/Upgrades/Migrations/v8Tov9/SchemaRefMigration.cs) uses [RestoredApi](studioctl-server/Upgrades/Migrations/v8Tov9/RestoredApi.cs). The assets must belong to this project and agree on the API package across targets, within the selected major and at or above its floor. The reader currently looks in the project's conventional `obj` directory. Missing or inconclusive evidence leaves the schema references alone and explains why.

A reusable check describes a fact with typed evidence. The migration decides whether to propose an edit, request manual work or wait for another check. The renderer chooses the words. External tools can supply diagnostics as text. A future client can group the decisions by rule, action and subject without interpreting those diagnostics.

## Follow a change

### A task binding

Suppose a data type declares `{"id":"model","taskId":"Task_1"}`.

1. [FormsMetadata](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/Metadata/FormsMetadata.cs) retains declarations and their source ranges. The [v8 view](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V8/V8TaskBinding.cs) reads the scalar. The [v9 view](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V9/V9TaskBinding.cs) reads only the list. Its [diagnostic](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V9/V9TaskIdFinding.cs) identifies the scalar the app ignores without loading an analyzer.
2. [TaskBindingPolicy](studioctl-server/Upgrades/Migrations/v8Tov9/TaskBindingPolicy.cs) returns a typed decision. `ConvertTaskId` proposes a one-element list and identifies the finding as `metadata.convertTaskId`. If a list already includes the task, the scalar is redundant. If the list excludes it, keep both declarations for review. [PDF planning](studioctl-server/Upgrades/Migrations/v8Tov9/PdfServiceTaskMigration/PdfMetadataPlan.cs) observes the same conflict before removing flags.
3. [MetadataTaskIds](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/Metadata/Editing/MetadataTaskIds.cs) edits the document. [The rule](studioctl-server/Upgrades/Migrations/v8Tov9/DataTypeTaskIdsMigration.cs) checks the resulting model and task assignments. Deleting the model would silence the diagnostic and fail verification. Later edits must satisfy the same check.

`app.dataTypeTaskIds` connects progress, decisions and changed files. The `metadata.convertTaskId` finding identifies each declaration, its data type, task, diagnostic and original UTF-16 range. [AppFiles](studioctl-server/Upgrades/Execution/AppFiles.cs) reuses the parsed metadata while the bytes match. A rule holding a previous revision retains its original evidence.

### A shared layout and a PDF

[V8LayoutSets](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V8/V8LayoutSets.cs) describes the mappings in `layout-sets.json`. Data processor generation, task-folder conversion, service pages and PDF planning all use this representation. [LayoutMigrations](studioctl-server/Upgrades/Migrations/v8Tov9/LayoutMigrations.cs) shares the captured legacy inputs between consumers. Page conversion and calculation planning each return their proposal and the layout sets they still need. Cleanup needs both answers, including an explicit empty answer. It can retire a set only if neither consumer needs it. The [layout tests](studioctl-server-tests/Upgrade/v8Tov9/V8Tov9LayoutPipelineTests.cs) cover two consumers retaining different sets. [LayoutSetMigration](studioctl-server/Upgrades/Migrations/v8Tov9/LayoutSetsMigration/LayoutSetMigration.cs) computes task copies and checks collisions.

An interrupted upgrade can have both a v8 mapping and v9 task folders. [TaskUiSettings](studioctl-server/Upgrades/Migrations/v8Tov9/TaskUiSettings.cs) knows when to consult the retained mapping. The [v9 settings document and edits](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V9/V9TaskSettingsEdit.cs) and [v9 model binding checks](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/V9/V9UiBindings.cs) operate on the supplied v9 documents. Transitional fallback belongs to the migration.

For example, one layout set might have a complete data model and a custom PDF while another lacks a binding. The PDF rule can use the first task folder if the same layout checks confirm that its settings and files already match the expected conversion. It keeps the old page and settings so that both copies still agree on the next run. A missing page or a conflicting edit in the task folder blocks that conversion. See [the partial conversion tests](studioctl-server-tests/Upgrade/v8Tov9/PdfServiceTaskMigratorTests.cs).

### A field used by two rules

[LayoutBinding](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/Layouts/LayoutBinding.cs) describes every control bound to a field, including repeated declarations and model-qualified references. Inline and file-backed lists use the same [option values](../common/dotnet/Altinn.Studio.Common/src/Domain/App/Forms/Layouts/LayoutOptionSource.cs). Common keeps the spelling, source range, query parameters and malformed entries visible. The server resolves files.

[Conditional rendering](studioctl-server/Upgrades/Migrations/v8Tov9/RuleConfiguration/ConditionalRenderingRules/ConditionalRuleInputMetadata.cs) reads the original page text held by the layout workspace. [Calculations](studioctl-server/Upgrades/Migrations/v8Tov9/RuleConfiguration/CalculationExpressions/CalculationInputOptions.cs) read the accepted pages after layout changes. For example, removing an empty `mapping` can make a dropdown's fixed list visible to the second step. Each step owns a [reader](studioctl-server/Upgrades/Migrations/v8Tov9/RuleConfiguration/RuleLayoutReader.cs) that reuses option files within that step. [These tests](studioctl-server-tests/Upgrade/v8Tov9/RuleLayoutReaderTests.cs) exercise both revisions.

The rules answer different questions. A visibility condition can consider the union of possible values. A numeric calculation needs proof that every control for the field supplies numeric strings. Expanding a checkbox calculation needs the same bounded set of values on every control. A second control offering free text invalidates all three assumptions.

### A removed C# API

[CSharpMigrations](studioctl-server/Upgrades/Migrations/v8Tov9/CSharpMigrations.cs) binds the source against the app's original dependencies before replacing them. [The scanner](studioctl-server/Upgrades/Migrations/v8Tov9/CSharpApiMigration/CSharpSourceScanner.cs) keeps the bytes it parsed. If a rewrite removes two imports, a usage on line 5 may now appear on line 3. [API matches](studioctl-server/Upgrades/Migrations/v8Tov9/CSharpApiMigration/CSharpSyntaxQueries.cs) preserve line 5 for source evidence and report line 3 in the edited file. A generated span has no original line.

On a v9 rerun the v8 compilation is unavailable. A syntax-only detector still needs to find outstanding work in the edited code. For example, both `settings.FooterFileName` and `settings?.FooterFileName` refer to a removed setting. Test both the original symbol and the syntax the user will see on retry.

## Add a rule

Put reusable app facts and document operations in Common. Put the transition in the appropriate [v9 rule family](studioctl-server/Upgrades/Migrations/v8Tov9). For example, [AppMigrations](studioctl-server/Upgrades/Migrations/v8Tov9/AppMigrations.cs) registers the binding rule with a read-only fallback.

```csharp
yield return Migration.Define(
    "app.dataTypeTaskIds",
    async context => DataTypeTaskIdsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken))
) with
{
    AnalyzeIfBlocked = async (files, token) =>
        DataTypeTaskIdsMigration.Plan(await files.ReadMetadata(token), canEdit: false).Findings,
};
```

- Return a [MigrationResult](studioctl-server/Upgrades/Planning/MigrationResult.cs) with a [DocumentEdit](studioctl-server/Upgrades/Planning/DocumentEdit.cs) for each changed path. Include expected bytes, proposed bytes and any condition that later revisions must satisfy. Absence differs from an empty file.
- Compose helpers before returning. A rule can use a local [MigrationResultBuilder](studioctl-server/Upgrades/Planning/MigrationResultBuilder.cs) for findings, document edits and folders to retire when empty. Multiple changes to a single document produce one replacement against the original bytes. See [project edits](studioctl-server/Upgrades/Migrations/ProjectFile/ProjectFileRewriter.cs) and [C# source edits](studioctl-server/Upgrades/Migrations/v8Tov9/CSharpApiMigration/CSharpSourceScanner.cs).
- Use `Migration.CheckSource` for an independent inspection. Only `Migration.RunTool` receives a writer. Use it when the SDK must observe intermediate revisions on disk, such as retrying restore after a package repair.
- Emit a stable [decision](studioctl-server/Upgrades/Reporting/UpgradeFinding.cs) with a code, action, severity, disposition and typed evidence. Add labels in [UpgradePresentation.Steps](studioctl-server/Studioctl/UpgradePresentation.Steps.cs) and render the detail in the [presentation adapter](studioctl-server/Studioctl/UpgradePresentation.cs). Use the decision type when a message needs specific data. For example, a [removed C# API](studioctl-server/Upgrades/Migrations/v8Tov9/CSharpApiMigration/RemovedApiSites.cs) and an [app setting](studioctl-server/Upgrades/Migrations/v8Tov9/AppSettingsMigration.cs) can both have the topic `Settings`. Only the API decision carries call sites. Keep tool diagnostics local. They may contain application data.
- Declare the prerequisite that actually supplies the input. A missing target version prevents application. Independent checks can continue if the journal is intact. A failed dependency restore after selecting a target leaves a manual action. Other verified edits can proceed, but schema URLs require a confirmed package version. Unexpected failures stop execution.
- For JSON rewrites prefer a targeted edit to the source document. When serialization is necessary, [JSON formatting](studioctl-server/Upgrades/Execution/JsonFormatting.cs) can reuse spacing between matching keys and elements. Values, comments and separators come from the proposal.
- Test the proposed bytes, a conflicting destination, a second run and the existing JSON projection. See the [pipeline tests](studioctl-server-tests/Upgrade/MigrationPipelineTests.cs) and [journal tests](studioctl-server-tests/Upgrade/ChangeJournalTests.cs).

## Progress and failures

[MigrationPipeline](studioctl-server/Upgrades/Execution/MigrationPipeline.cs) validates unique IDs and prerequisite order before each batch. It runs the rules sequentially. `Requires` adds prerequisites. A rule can depend on earlier batches. The caller can choose project upgrade, local Studio references or a file-only run. All three use the same pipeline and journal.

| Situation | Work the engine can still do |
| --- | --- |
| A rule needs manual work | Carry the decision forward. Independent verified changes can proceed. A rule marked `RequiredForApplication` withholds the proposal. |
| A prerequisite is missing | Propagate the original causes. Run an optional `AnalyzeIfBlocked` inspection without a writer. Its findings and the blocked edit remain visible together. |
| A required tool input is unavailable | Withhold publication. Check that the journal still accounts for the tree before continuing independent work. |
| A rule fails unexpectedly | Stop executing rules. Record the remaining registered work as unexamined. |
| The caller cancels | Propagate cancellation and dispose of the workspace. Publication can have already written files. |

[UpgradeReport](studioctl-server/Upgrades/Reporting/UpgradeReport.cs) sends transient starts and retains one terminal observation per operation even without a listener. Each completed rule carries an immutable [step](studioctl-server/Upgrades/Reporting/UpgradeStep.cs). A step can group parts that share an edit batch. The same rule ID connects decisions, progress and file ownership. A consumer can group evidence under an action and subject, then expand individual locations. Rendering never determines whether a rule succeeded.

## Publication

[UpgradeEngine](studioctl-server/Upgrades/Planning/UpgradeEngine.cs) creates a private tree from the working files. [ChangeJournal](studioctl-server/Upgrades/Execution/ChangeJournal.cs) checks ownership and expected input revisions. By default the final tree must match the journal, including after tools run. Unexpected writes outside excluded build directories invalidate the proposal. Disposing an unapplied [plan](studioctl-server/Upgrades/Planning/UpgradePlan.cs) discards it.

The [older commands](studioctl-server/Upgrades/Migrations/UpgradeMigrations.cs) run their existing importers inside the same private tree. Only the legacy adapter infers file changes by comparing snapshots. The frontend importer also declares the folder it may move. An empty source folder left behind would be mistaken for a layout set on the next run. The plan records only folders that actually disappeared, and publication preserves any new children.

The [assessment](studioctl-server/Upgrades/Planning/UpgradeAssessment.cs) is the immutable part of the plan. It retains the input and candidate digests, checks, operations, decisions and proposed changes. Only the plan can publish the verified working copy. [UpgradeSummary](studioctl-server/Studioctl/UpgradeSummary.cs) retains that assessment and adds the host outcome and a receipt per proposed path. Both snapshots use the same recorded operations. If Git staging fails, the caller can still see that planning succeeded and which files reached disk. The [buffered response](studioctl-server/Studioctl/AppUpgradeResult.cs) reports the failure in the error field and omits the successful staging message.

Retained plans revalidate the full source snapshot. The server applies immediately and checks the destinations, allowing unrelated edits to coexist. Both modes check the entire write set before the first write and each destination again before replacement. Replacements precede deletions. Only explicitly retired, still-empty directories are removed. Cancellation or an I/O error can interrupt publication between files. Inspect the receipt and the checkout before retrying. A verified proposal, an applied change and a staged change are separate facts.

With automatic staging the host checks new paths against Git's ignore rules before applying any change. A move to an ignored path could otherwise leave only the source deletion in the next commit. The host checks again when preparing the index. If the ignore rules changed in the meantime, the working copy can contain the upgrade, but the index remains unchanged. The failure identifies the affected path. `--allow-dirty` skips automatic staging and both checks.

## Verify a change

Use [TestApp](../common/dotnet/Altinn.Studio.Common.AppTesting/TestApp.cs) with `Empty()` for incomplete repositories, `MinimalV8()` for projects and `FromTemplate` for supplied template files. [Shared binding cases](../common/dotnet/Altinn.Studio.Common.AppTesting/TaskBindingApps.cs) exercise the domain and the server. From `src/cli` the following synthetic test checks the public response with one safe binding and one conflict.

```sh
dotnet test studioctl-server-tests --filter FullyQualifiedName~BufferedResponseKeepsTheExistingShape
```

Choose the smallest check that exercises the change. Keep a synthetic regression test for each bug found in a private app.

| When | Check |
| --- | --- |
| Editing a rule | Run its focused tests. Include an ordinary input, a conflict or blocked prerequisite and a second run. |
| Changing a rule family | Compare the installed commands on a short manifest of affected snapshots. Include a case where the rule should do nothing. |
| Changing shared document handling or rule ordering | Run the offline test over the full manifest. Include installed cases for anything that depends on project targeting, restore or semantic analysis. |
| Establishing a baseline or preparing for review | Compare installed commands across the full manifest, including original builds, staged builds and reruns. Record both commits, the input inventory, SDKs and package feeds. |

Run `make test`, `make lint`, `make dev-install` and both Common test projects before review. For private snapshots, put one absolute repository root per line in a UTF-8 file outside the checkout.

```sh
STUDIOCTL_UPGRADE_CORPUS=/private/roots.txt dotnet test studioctl-server-tests \
  --filter FullyQualifiedName~OfflineUpgradeCorpusTests.LocalSnapshots \
  --logger 'console;verbosity=detailed'
```

The [file-only test](studioctl-server-tests/Upgrade/OfflineUpgradeCorpusTests.cs) checks ownership, input integrity and repeatability, including outstanding manual actions. It skips project targeting, semantic compilation and restore. This test uses no package feed. The installed comparison uses normal NuGet resolution. For staging, diagnostics, package resolution and build comparisons, run the [paired CLI test](internal/upgradeparity/README.md) on disposable copies. Keep source, identities, logs and diffs private. Matching failures establish equivalent handling only.

Start with a short manifest that includes apps known to build, additional dependencies, an interrupted upgrade and known manual work. Use normal package sources and a warm cache. Check the actual target, package resolution and coverage of semantic analysis before expanding the run. A cache avoids repeated downloads. A restricted feed changes what the resolver can find and can force both commands down the same fallback path. Establish a representative pilot before expanding the comparison.

Count the original build, the command outcome and the build of the staged commit separately. Investigate every lost passing build, lost manual action, new fallback or edit on a rerun. An upgrade can complete its checks while the app still fails to compile. Keep those cases visible even when both versions behave alike.
