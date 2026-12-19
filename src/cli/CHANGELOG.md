# Changelog

All notable changes to studioctl will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Entries should describe only user-facing functionality in clear, user-friendly language; omit implementation details that do not affect how people use the product.
Section ordering: Added, Changed, Fixed, Removed, Security, Deprecated.

## [Unreleased]

### Added

- `studioctl app upgrade v9` removes the items in `App/App.csproj` that copy `RuleHandler.js`, as the v9 template has none. v9 does not read `RuleHandler.js`. ([#22679](https://github.com/Altinn/altinn-studio/pull/22679))

### Changed

- `studioctl app upgrade` ([upgrade guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/upgrade/), [#22648](https://github.com/Altinn/altinn-studio/pull/22648), [#22649](https://github.com/Altinn/altinn-studio/pull/22649))
    - Selects one upgrade from the app directory when you omit the kind.
    - Replaces `Altinn.App.Api.Experimental` and `Altinn.App.Core.Experimental` with regular packages on major upgrades.
    - Shows live progress, groups changes by file and highlights blockers.
    - `--dry-run` previews changes without editing or staging files.
    - `--verbose` includes migration messages. `--json --summary` returns only the report and `exitCode`.

### Fixed

- `studioctl app upgrade` no longer warns "No instances of MSBuild could be detected" when the .NET 11 SDK is the only one installed. It compiles the app again, so the C# migrations leave less for you to check. ([#22702](https://github.com/Altinn/altinn-studio/pull/22702))
- `studioctl app upgrade v9` moves `Altinn.App.Clients.Fiks` to the same v9 version as `Altinn.App.Api`. Before, Fiks Arkiv apps were left on the v8 package. Run the upgrade again on apps you have already upgraded. ([#22235](https://github.com/Altinn/altinn-studio/pull/22235))
- `studioctl app upgrade v9` also moves `Altinn.App.Clients.Fiks.Experimental`, and a pull request build of a later version than the upgrade's, to the released package. It warns that a release has a pull request's changes only once that pull request is merged. ([#22235](https://github.com/Altinn/altinn-studio/pull/22235))
- `studioctl app upgrade v9` ports v8 service tasks: it adds a `DefineExecute` that runs `Execute` as one stage, has `Execute` take a `StageContext`, and changes `FailedAbortProcessNext()` to `FailedPermanent(...)`. Before, the app did not build after the upgrade. ([#22235](https://github.com/Altinn/altinn-studio/pull/22235))
- `studioctl app upgrade v9` builds the app when it is done and lists the build errors as to-dos. Before, it could say the upgrade needed some manual follow-up without saying that the app did not build. ([#22239](https://github.com/Altinn/altinn-studio/pull/22239))
- `studioctl app upgrade v9` removes a gateway that routes on `gatewayAction` right after a pdf, subformPdf or eFormidling task the app already had, when it has only a `reject` branch and one other, and names any other such gateway. In v9 those tasks end with no action, and the app did not build with the gateway. ([#22239](https://github.com/Altinn/altinn-studio/pull/22239))
- `studioctl app upgrade v9` removes the feedback task after a Fiks Arkiv task, and a gateway after it that sends `reject` where the gateway before it does, and connects what came before it to what came after. Where it cannot, the to-do says how to do it. ([#22239](https://github.com/Altinn/altinn-studio/pull/22239))

## [0.1.0-preview.37] - 2026-12-18

### Added

- `studioctl app upgrade v9` removes the subscription key from the app's settings and code, and lists the platform access token, `JWTCookieAuthentication` and claim type code to change, with what to write instead. ([#21765](https://github.com/Altinn/altinn-studio/issues/21765))
- `studioctl app upgrade v9` deletes unused usings of packages v9's app libraries no longer bring, such as the Azure SDK, MSAL and `Microsoft.Azure.KeyVault`, and lists the code that still uses them, such as `ConfigurationErrorsException`, with the package to reference, unless the app references it itself. ([#22656](https://github.com/Altinn/altinn-studio/pull/22656))
- `studioctl app upgrade v9` replaces service classes that v9 makes internal, such as `DataClient` and `PdfService`, with their interface, and removes registrations like `AddTransient<IDataClient, DataClient>()` that repeat the libraries' own. It still lists uses it cannot replace, such as `new DataClient(...)`. ([#22610](https://github.com/Altinn/altinn-studio/pull/22610))
- On Windows, the file properties of `studioctl.exe` and `studioctl-server.exe` show the product name `Altinn Studio`, the original file name and the release version. IT administrators can use these details in application control rules. ([#21082](https://github.com/Altinn/altinn-studio/issues/21082))
- `studioctl app upgrade v9` converts v8 task and process hooks to separate v9 handlers and keeps their registration order, even when several run for the same task. It moves supported Storage calls to the instance data mutator, including form replacements whose result the app ignores. It lists calls that need manual changes. The upgrade requires Altinn.App 9.0.0-preview.18 or later. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- `studioctl app upgrade v9` replaces a process-end hook that only deletes a single app-owned element per data type with `autoDeleteOnProcessEnd`. For a hook that unlocks a form in a later task, it explains the effects of adding that task to `taskIds` and leaves the decision to you. ([#21531](https://github.com/Altinn/altinn-studio/pull/21531))
- Digitaliseringsdirektoratet signs the Windows versions of `studioctl`, `studioctl-server` and `install.ps1`. Organizations that restrict DLLs by publisher may need separate rules for bundled third-party libraries. ([#21082](https://github.com/Altinn/altinn-studio/issues/21082))
- Localtest keeps the result a workflow step saves with its changes and returns it when the step repeats its save before the instance changes again, as Altinn Storage does. ([#22176](https://github.com/Altinn/altinn-studio/pull/22176))
- `studioctl app upgrade v9` renames an app's assembly from `Altinn.App` to `Altinn.Application`, the name the template has, together with the Dockerfile and VS Code launch configuration that start it, and C# code that loads it by name. Namespaces stay `Altinn.App`. ([#19786](https://github.com/Altinn/altinn-studio/issues/19786))
- `studioctl app upgrade v9` removes `App/JWTValidationCert.cer` and the item in `App/App.csproj` that copies it, as the v9 template has neither. Nothing reads the file. When your code names the file, the upgrade keeps both and tells you. ([#22379](https://github.com/Altinn/altinn-studio/pull/22379))
- `studioctl app upgrade v9` sets up signing tasks for v9. Signature and signee-state data types get `allowedContributors` of `["app:owned"]`, `actionRequiredToRead` and `actionRequiredToWrite`, granted to the service owner in `policy.xml`, as v9 requires. A signing task that lists `sign` and requires no signature gets a `minCount` of 1, and `runDefaultValidator` with a signee provider, or else a to-do. ([#22207](https://github.com/Altinn/altinn-studio/pull/22207))
- `studioctl app upgrade v9` reports each use of `IAppEvents`, which version 9 removes, and says which version 9 handler the code moves to. ([#21877](https://github.com/Altinn/altinn-studio/pull/21877))
- Localtest lets a workflow step check whether its save is already committed before it runs again: a save with no changes under the step's key returns the committed result, or no content when nothing is committed, as Altinn Storage does. ([#22334](https://github.com/Altinn/altinn-studio/pull/22334))
- `studioctl app upgrade v9` moves email and SMS orders from `IEmailNotificationClient` and `ISmsNotificationClient` to `INotificationOrderClient`, and lists the orders it cannot move. v9 no longer has the old clients. ([notifications](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/notifications/), [Altinn/altinn-notifications#1483](https://github.com/Altinn/altinn-notifications/issues/1483))
- `studioctl app upgrade v9` rewrites user id reads, such as `GetUserIdAsInt()` and the `urn:altinn:userid` claim, in `IInstantiationProcessor`, `ISigneeProvider`, eFormidling and Fiks Arkiv code to `IAuthenticationContext`, adding it to the constructor if needed. In v9, their HTTP context holds no user. ([#22435](https://github.com/Altinn/altinn-studio/issues/22435))
- `studioctl app upgrade v9` handles the `language` parameter v9 removed from `IValidationService.ValidateInstanceAtTask` and `ValidateIncrementalFormData`: ([#22463](https://github.com/Altinn/altinn-studio/pull/22463))
    - removes the argument from calls, and asks you to check that the data accessor has that language, which v9 validates in
    - lists app classes that implement `IValidationService`, for you to remove the parameter
- `studioctl app upgrade v9` handles the removed `RowRemovalOption`, since v9 always deletes hidden repeating group rows: ([#22463](https://github.com/Altinn/altinn-studio/pull/22463))
    - removes the argument from `LayoutEvaluator.RemoveHiddenData`, `GetCleanAccessor`, `RemoveField` and `RemoveDataField`
    - lists calls that kept hidden rows, such as `SetToNull` or `GetCleanAccessor()` without an argument, for you to check, since row indexes change
- `studioctl app upgrade v9` lists where an app uses the components `SimpleTable` and `AddToList`, which v9 no longer has, and says what to replace them with. ([#22046](https://github.com/Altinn/altinn-studio/issues/22046))
- `studioctl app upgrade v9` removes `UseOpenTelemetry`, `UseOpenTelemetryCollector`, `OTEL_*` and the `ApplicationInsights` settings from `appsettings*.json`, deletes unused `Microsoft.ApplicationInsights` usings, and reports other code that uses the Application Insights SDK or `UseOtlpExporter()`, with what to use instead. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- `studioctl app upgrade v9` removes `LoadAppConfig()` and the app's own `AddUserSecrets<T>()`, which v9 does in their place, and what that leaves empty. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- `studioctl app upgrade v9` removes the settings the runtime supplies, such as the platform addresses and the address the app listens on, from `appsettings*.json`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- `studioctl app upgrade v9` writes `deployment/app.yaml` from `deployment/values*.yaml` and the IngressRoutes in `deployment/templates`, and lists in `secrets` the Key Vault secrets the code reads. It removes the files whose settings v9 applies, and names each setting it does not apply, with what to do instead. ([#22654](https://github.com/Altinn/altinn-studio/pull/22654))
- `studioctl app upgrade v9` reads secrets from `IConfiguration` instead of `ISecretsClient`, which v9 removes: `await secrets.GetSecretAsync("Section--Key")` becomes `secrets["Section:Key"]`. It lists the calls whose secret name it cannot tell, and an app's own Key Vault configuration provider. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- `studioctl app upgrade v9` removes `AddAzureKeyVaultAsConfigProvider()`, since the runtime puts the app's secrets into its configuration, and the `if` that leaves empty. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- `studioctl app build` and `studioctl app run --mode container` build an app without a Dockerfile with Studio's default for its line of base images, as a deploy does. ([#22379](https://github.com/Altinn/altinn-studio/pull/22379))
- `studioctl app upgrade v9` turns the eFormidling service task it adds off for Development with `<altinn:disabled env="development">`, since a local run has no eFormidling and v9 does not start locally with the task on. ([#22373](https://github.com/Altinn/altinn-studio/pull/22373))

### Changed

- `studioctl app upgrade v9` upgrades apps from v8 to v9 faster. ([#22643](https://github.com/Altinn/altinn-studio/pull/22643))
- `studioctl app upgrade v9` moves the app's Dockerfile to the forms app base images, which carry .NET's patches, time zones and globalization data. It removes a Dockerfile that then builds as Studio's default does, unless a Compose file builds with it. A stage installing other packages stays on Microsoft's image, with a warning. You move `App/Dockerfile` yourself. ([#19786](https://github.com/Altinn/altinn-studio/issues/19786))
- `studioctl app upgrade v9` awaits a synchronous `LayoutEvaluator.RemoveHiddenData` call in an async method, since v9 only has the async method. It still lists the calls it cannot await. ([#22463](https://github.com/Altinn/altinn-studio/pull/22463))
- `studioctl app upgrade` stops before changing any files when Git ignores a destination path. ([#22541](https://github.com/Altinn/altinn-studio/pull/22541))
- `studioctl app upgrade v9` leaves the app untouched when it cannot select a target version, while still reporting independent checks. ([#22541](https://github.com/Altinn/altinn-studio/pull/22541))
- `studioctl app upgrade v9` removes every override of `form_filler.required_label`, with a warning that names the removed text, and keeps overrides of `form_filler.required_description`. ([#22356](https://github.com/Altinn/altinn-studio/issues/22356))
- `studioctl app upgrade v9` no longer tells you to register only one `IOnProcessEndedHandler` when it reports `IProcessEnd` or `IAppEvents`, since version 9 now runs every one an app registers. ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))
- `studioctl app upgrade` for `frontend-v4`, `backend-v8` and `v9` ([#22618](https://github.com/Altinn/altinn-studio/pull/22618))
    - reports what each step found and changed
    - summarizes unchanged steps unless you use `--json`
    - preserves formatting, comments and line endings in unchanged sections
    - `v9` lists referenced v8 packages without a v9 version for you to update
    - `v9` warns when your code loses a transitive dependency
- `studioctl app upgrade v9` reports TODO only for steps you must finish by hand: ([#22616](https://github.com/Altinn/altinn-studio/pull/22616))
    - notes on what still works as in v8, such as an obsolete setting it could not remove, are now WARN
    - missing eFormidling registration or configuration, which stops v9 at startup, is now TODO
- `studioctl app run` runs a v9 app with the setup Studio deploys it with, so the settings the runtime supplies, such as the platform's addresses, don't belong in `appsettings.json`. `studioctl app env` prints the same for an IDE. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- studioctl stops, and says why, when it can't tell which runtime version an app runs on, such as a forms app whose `deployment/app.yaml` sets `runtimeVersion`. For an app whose files don't show its library version, such as one on the libraries' source, name it with `--runtime-version N`. It warns when Studio would refuse to release the app. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))

### Fixed

- `studioctl app upgrade` now lists files, line numbers and symbols under `Found at:` for removed APIs. The `--json` output includes known locations for each message. ([#22677](https://github.com/Altinn/altinn-studio/pull/22677))
- `studioctl app upgrade v9` preserves the UTF-8 byte order mark in C# files it rewrites. ([#21488](https://github.com/Altinn/altinn-studio/pull/21488))
- On Windows, `studioctl app upgrade` stops before changing any files if another program has locked a file it needs to replace or delete. Close the named file and try again. ([#22595](https://github.com/Altinn/altinn-studio/pull/22595))
- `studioctl app upgrade v9` no longer misses text resource files whose `resources`, `id`, or `value` JSON property names use different casing (such as `Resources` or `Id`). ([#22594](https://github.com/Altinn/altinn-studio/pull/22594))
- `studioctl app upgrade v9` gives the `data` task type to a task that only has the old `altinn:tasktype="data"` attribute, and warns you to check it. v8 ignored the attribute and ran the task without a type. v9 stops at startup while a task has no type. The upgrade lists other tasks without a type for you to fix.
- `studioctl app upgrade v9` gives a `Heading` without a `size` the size `S`, which was the default in v8. v9 requires `size`, and LocalTest, TT02 and Altinn Studio's preview show a configuration error in place of a heading without one. A heading an earlier upgrade left without a size gets it too.
- `studioctl app upgrade v9` keeps one source of options per component: the one app-frontend uses, `source` before a non-empty `optionsId` before `options`. A form whose layout named more than one, such as an empty `optionsId` next to `options`, failed to open in v9. The upgrade warns where it removes a source that held something.
- `studioctl app upgrade v9` removes component properties set to `null`, such as `"hidden": null`, which app-frontend reads as left out. Where v9 validates layouts, in LocalTest, TT02 and Altinn Studio's preview, it showed a configuration error in place of such a component. A `null` inside an expression stays.
- `studioctl app upgrade v9` removes layout properties app-frontend never read: `autocomplete` on Dropdown and similar components, `isCompact` in a Summary2 override, and repeating-group texts and bindings on a Group. Altinn Studio's preview showed a configuration error in place of such a component.
- `studioctl app upgrade v9` moves `Altinn.Codelists` to its newest version 9 release. An app that kept a version for v8 built, but stopped at startup with a `TypeLoadException` for `GetAppOptions`.
- `studioctl app upgrade v9` no longer leaves partial edits on failure or repeats edits on rerun: ([#22541](https://github.com/Altinn/altinn-studio/pull/22541))
    - skips layout pages with duplicate keys and keeps conflicting `taskId`/`taskIds` for review
    - preserves non-UTF-8 C# bytes, existing JSON spacing, and hand-edited calculation processors
- `studioctl app upgrade v9` accepts lowercase `version` attributes, reads JSON comments in settings files, and keeps higher `Altinn.App` package pins. ([#22541](https://github.com/Altinn/altinn-studio/pull/22541))
- `studioctl app upgrade backend-v8` no longer downgrades apps already on a newer `Altinn.App` version. ([#22541](https://github.com/Altinn/altinn-studio/pull/22541))
- On affected Windows 11 installations, `studioctl app run` no longer times out with "no matching app metadata endpoint was discovered" when the app is already listening. ([#21931](https://github.com/Altinn/altinn-studio/pull/21931))
- Requests to an app started with `studioctl run`, such as a long-running service task, no longer fail with 502 Bad Gateway after 100 seconds. They can now take up to 2 hours. ([#21382](https://github.com/Altinn/altinn-studio/issues/21382))
- Localtest no longer half applies a save, or blocks its idempotency key, when the request is aborted during the save. A step that retries its save is no longer applied twice or refused. ([#22176](https://github.com/Altinn/altinn-studio/pull/22176))
- `studioctl app upgrade backend-v8` no longer leaves an app that fails to restore with `NU1605` for `Swashbuckle.AspNetCore`, or to compile because a `using` directive is missing. ([#22618](https://github.com/Altinn/altinn-studio/pull/22618))

## [0.1.0-preview.36] - 2026-12-08

### Added

- `studioctl app upgrade v9` tells you to deploy the first v9 version at a quiet time when the app has a feedback task, since v9 won't move on instances waiting there for an eFormidling or Fiks Arkiv receipt. ([#21261](https://github.com/Altinn/altinn-studio/pull/21261))
- `studioctl app upgrade v9` sets `AppSettings:RemoveHiddenData` to `false` for apps whose layouts can hide fields that hold data, so hidden data is kept as in v8 instead of being deleted when a task ends. Remove the setting to use the v9 default. ([#21251](https://github.com/Altinn/altinn-studio/pull/21251))
- `studioctl app upgrade v9` removes code in `ProcessDataRead` that unlocks, writes and locks the form being read, which v9 refuses while it creates the payment receipt. Changes the method makes to the form are still shown, but no longer saved. ([#21480](https://github.com/Altinn/altinn-studio/pull/21480))

### Changed

- The notice that a newer `studioctl` is available no longer delays commands. studioctl looks for new releases in the background and shows what it found from the next command. ([#22302](https://github.com/Altinn/altinn-studio/pull/22302))
- `studioctl app env` and other commands that use Docker or Podman answer faster. ([#22301](https://github.com/Altinn/altinn-studio/pull/22301))
- `studioctl run` and `studioctl app env` send the app's telemetry to the collector of `studioctl env up --monitoring` while it runs, with metrics every 15 seconds, so Grafana shows the app's traces, metrics and logs. Without the collector, the app gets no OpenTelemetry settings. ([#21524](https://github.com/Altinn/altinn-studio/pull/21524))
- `studioctl app upgrade v9` tells you to remove a feedback task after a Fiks Arkiv task, as it already did after an eFormidling task. ([#21261](https://github.com/Altinn/altinn-studio/pull/21261))

### Fixed

- Service tasks and PDFs in local runs no longer fail when your app's `testData.json` replaces the built-in test users. Localtest knows every service owner as a party and gives a service owner's token the org's own organization number. ([#22366](https://github.com/Altinn/altinn-studio/pull/22366))

## [0.1.0-preview.35] - 2026-11-30

### Added

- `studioctl auth token [--env ENV]` prints the API key you logged in with, so scripts and other tools can call Studio as you, for example with `$(studioctl auth token)`. ([#21867](https://github.com/Altinn/altinn-studio/pull/21867))
- `studioctl app upgrade v9` names the custom task types in your process, such as `sftp`. Keep each one's `Type` string when you port its task class, or instances started under v8 can't finish that task. ([#21979](https://github.com/Altinn/altinn-studio/pull/21979))
- `studioctl app upgrade v9` sets `"onProcessEnd": { "confirm": true }` in `applicationmetadata.json` for apps whose eFormidling task, or Fiks Arkiv task with `markInstanceComplete` on, confirmed instances as complete in v8. The v9 tasks no longer confirm by themselves. The upgrade removes `markInstanceComplete` from `appsettings*.json`. ([#21944](https://github.com/Altinn/altinn-studio/pull/21944))

### Changed

- Localtest lets apps delete locked data, and change locked data of a data type with `taskIds`, as Altinn Storage does. A change outside the data type's tasks is still refused with `409 Conflict`. ([#22098](https://github.com/Altinn/altinn-studio/pull/22098))
- `studioctl app upgrade v9` reports `ProcessTaskDataLocker` and `IProcessTaskDataLocker` as removed in v9. Before, it pointed code that used the class to the interface. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- `studioctl app upgrade v9` writes service tasks and process tasks for the current v9 pipeline API ([#22104](https://github.com/Altinn/altinn-studio/pull/22104)):
    - run again, it rewrites code written for an earlier v9 preview, such as `Finally` and `ConcludeOnReplies` to `Stage` and `ExternalStage`, and reports what it cannot rewrite
    - the `DefineStart`, `DefineEnd` or `DefineAbandon` it adds for v8 work takes `PipelineBuilder.Lifecycle`
- `studioctl app upgrade v9` reports preview code that creates `SuccessfulHandlerResult` or `FailedHandlerResult`, or holds a factory's result as one, with the `HandlerResult` factory to use instead. Type tests such as `result is FailedHandlerResult` keep working and are left alone. ([#22131](https://github.com/Altinn/altinn-studio/pull/22131))

### Fixed

- `studioctl app upgrade v9` changes `pdf`, `subformPdf`, `eFormidling` and `fiksArkiv` tasks declared as `<bpmn:task>` in `process.bpmn` to the `<bpmn:serviceTask>` element v9 requires. Before, the app did not build after the upgrade. ([#21266](https://github.com/Altinn/altinn-studio/pull/21266))
- `studioctl app upgrade v9` compiles apps that use C# 14 or C# 15 syntax, such as `extension` blocks, the `field` keyword and unions, so its C# migrations keep using exact symbol information instead of falling back to syntax-based detection, which may over-report. ([#22110](https://github.com/Altinn/altinn-studio/pull/22110))
- In Localtest, a process transition no longer stays in `processing` when the workflow engine runs a step again after that step deleted or replaced a file, as the payment task does with an unfinished payment. Localtest now serves the file as it was, as Altinn Storage does. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))

## [0.1.0-preview.34] - 2026-11-20

### Added

- `studioctl app upgrade v9` reports navigation validation settings that may behave differently or need review, including CustomButton actions configured in layouts. TODOs identify what to review and test. Your settings are kept. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#navigasjonskomponenter-bruker-egne-valideringsinnstillinger), [#21845](https://github.com/Altinn/altinn-studio/pull/21845), [#21848](https://github.com/Altinn/altinn-studio/pull/21848))
- `studioctl env up --port <port>` serves localtest on a port other than 8000, and `run`, `app env` and `env status` use that port until `env down` or `env reset`. ([#21818](https://github.com/Altinn/altinn-studio/issues/21818))
- `studioctl app upgrade v9` migrates calculations: ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))
    - converts `calculations` in `models/*.calculation.json` to the v9 list, keeping comments and formatting. A file whose calculations would not load in v9, such as one without an `expression`, is left as it is and reported as a TODO that says what to fix
    - reports app code that calls the removed `IAppResources.GetCalculationConfiguration`

### Changed

- `studioctl app upgrade v9` converts supported legacy JavaScript calculations to expressions, so calculated values update in the browser before saving. ([#21291](https://github.com/Altinn/altinn-studio/pull/21291))
- `studioctl app upgrade v9` removes `applicationUrl` from the `App` profile in `Properties/launchSettings.json`, since studioctl gives the app its address when it runs it. ([#21818](https://github.com/Altinn/altinn-studio/issues/21818))
- `studioctl app upgrade v9` now requires the stable .NET SDK 11.0.100 or newer. Release candidates of .NET 11 are no longer accepted. ([#21863](https://github.com/Altinn/altinn-studio/pull/21863))

### Fixed

- `studioctl app upgrade v9` adds PDF service tasks only where v8 made a PDF ([#21998](https://github.com/Altinn/altinn-studio/pull/21998)):
    - none when nothing in the app creates the task's data type
    - on the `sign` branch of a gateway after a signing task
    - a to-do instead for other gateways routing on `gatewayAction`
- Apps upgraded with `studioctl app upgrade v9` show calculated totals and warnings for the current input instead of the previous edit. ([#21297](https://github.com/Altinn/altinn-studio/pull/21297))
- `studioctl app upgrade v9` converts the remaining legacy calculations to readable C# methods on the app's data model, for the app developer to review and refine. ([#21291](https://github.com/Altinn/altinn-studio/pull/21291))
- Behind a TLS-intercepting proxy, such as a corporate network, PDFs from `studioctl env up` no longer time out or render without fonts. Set `STUDIO_CA_BUNDLE` to a PEM bundle with your system's CAs and the proxy's CA, then run `studioctl env down` and `studioctl env up`. Certificates studioctl cannot read are left out, with a warning. ([#21843](https://github.com/Altinn/altinn-studio/pull/21843))
- Installing studioctl on Windows: ([#21832](https://github.com/Altinn/altinn-studio/pull/21832))
    - adds it to your PATH, so `studioctl` works in the PowerShell window you installed from and in new terminals. `studioctl self uninstall` removes it from your PATH
    - no longer leaves strict mode and `$ErrorActionPreference = 'Stop'` on in that window

## [0.1.0-preview.33] - 2026-11-09

### Changed

- `studioctl app upgrade v9` moves the Altinn.App packages to the latest v9 release, at least `9.0.0-preview.10`, also for apps already on v9. An app on `9.0.0-preview.8` or `9.0.0-preview.9` with `taskIds` in `applicationmetadata.json` has lost its data types' tasks: run the upgrade again. ([#21816](https://github.com/Altinn/altinn-studio/pull/21816))

## [0.1.0-preview.32] - 2026-11-09

### Added

- `studioctl app upgrade v9` binds data types to tasks with `taskIds`:
    - replaces `taskId` with `taskIds` in `applicationmetadata.json` ([#21475](https://github.com/Altinn/altinn-studio/pull/21475))
    - removes `AppSettings:EnforceDataTypeTaskId` and points out when it was off, since the app APIs now always refuse writes to a data type outside its tasks ([#21464](https://github.com/Altinn/altinn-studio/pull/21464))

### Changed

- Localtest refuses, with `409 Conflict`, a change to a data type's data outside the tasks in its `taskIds`, as Altinn Storage does, also during a process transition. Once the process has ended it allows only the deletion `autoDeleteOnProcessEnd` asks for. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))

### Fixed

- `studioctl app upgrade v9` points the gateways after an eFormidling service task it adds at the data model of the task's layout set, as v8 evaluated them, instead of the task's first form in `applicationmetadata.json`. A gateway the PDF service task step already pinned keeps its value; without a layout-set data model it asks you to set it. ([#21475](https://github.com/Altinn/altinn-studio/pull/21475))

## [0.1.0-preview.31] - 2026-11-06

### Added

- Localtest gives persons and system users the access packages (`accessPackages`) in `testData.json`, so app policy rules on access packages decide as in the platform. Roles also give the packages Access Management gives for them, such as most packages for daglig leder (`DAGL`). The built-in user Pengelens Partner holds `lonn` and `regnskapsforer-med-signeringsrettighet` for DDG Fitness. ([#21743](https://github.com/Altinn/altinn-studio/pull/21743))

### Changed

- Breaking: The built-in Localtest users no longer hold daglig leder (`DAGL`) for themselves, as a person cannot. They keep `REGNA` and `PRIV`, so an app policy that grants only `DAGL` no longer lets them act for themselves. ([#21743](https://github.com/Altinn/altinn-studio/pull/21743))
- Breaking: Container runtimes must support Docker API 1.40 or newer for automatic version selection. Upgrade Docker Engine installations older than 19.03. ([#21702](https://github.com/Altinn/altinn-studio/pull/21702))
- Set `DOCKER_API_VERSION` as `major.minor`, such as `1.41`. Malformed values such as `1.41.0` now prevent connections configured with `DOCKER_HOST`. ([#21702](https://github.com/Altinn/altinn-studio/pull/21702))

### Fixed

- In Localtest, a sub-unit gets the roles held for its main unit in authorization decisions, as in the platform, and every person gets the citizen access packages (`innbygger-*`) for themselves. ([#21743](https://github.com/Altinn/altinn-studio/pull/21743))
- With Podman, `studioctl app build` and `studioctl run` leave out the files an app's `Dockerfile.dockerignore` excludes, as they do with Docker. ([#21584](https://github.com/Altinn/altinn-studio/issues/21584))
- `studioctl doctor` shows the Docker API version in use as _Client_, such as 1.41 with Podman, instead of an incorrectly reported 1.51. ([#21702](https://github.com/Altinn/altinn-studio/pull/21702))
- With app-localtest running, an app started with `dotnet run` or from an IDE reaches it again instead of reporting `Localtest API could not be reached` because studioctl is installed. ([#21731](https://github.com/Altinn/altinn-studio/pull/21731))

## [0.1.0-preview.30] - 2026-10-29

### Added

- `studioctl app upgrade v9` removes the `Start`, `End` and `Abandon` members of app `IProcessTask` implementations that do nothing. For one that does work, it adds a `DefineStart`, `DefineEnd` or `DefineAbandon` that stops the build, with a comment on porting that work to stages. ([#21595](https://github.com/Altinn/altinn-studio/pull/21595))
- `studioctl app upgrade v9` reports classes that implement the removed `IProcessEnd`, and their registrations, and points to `IOnProcessEndedHandler` instead. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- `studioctl app upgrade v9` removes the `JsonObjectInDataResponse` feature flag from the appsettings files, and points out when it was off, since clients of the data API then get validation issues as JSON instead of text. ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
- Localtest has a _Messages_ page that shows the messages apps have sent, with their attachments, and the emails and SMS messages that would have gone out. A button clears them without resetting the rest of your data. ([#21224](https://github.com/Altinn/altinn-studio/pull/21224))
- Localtest answers the Correspondence API, so apps that send messages, such as the signing call to action and the receipt with the signed documents, work locally. Messages are published at once, and their email and SMS notifications are recorded, not sent. Localtest checks requests against selected rules of the real API, with the same error codes. ([#21177](https://github.com/Altinn/altinn-studio/pull/21177))
- `studioctl env up --monitoring` shows the workflow engine's traces, metrics and logs, as service `workflow-engine-app`, and adds a Workflow Engine dashboard to Grafana. ([#21189](https://github.com/Altinn/altinn-studio/pull/21189))
- `studioctl doctor` shows how much disk space studioctl uses for logs, localtest data and the studioctl server, and in total. `studioctl env reset` deletes the localtest data. ([#21447](https://github.com/Altinn/altinn-studio/pull/21447))
- `studioctl app upgrade v9` moves subform PDF tasks to `subformUiFolder`, which names the subform's UI folder, and removes the Subform component copy from the task's own UI folder, along with the folder when nothing else in it is used. The PDFs carry the metadata key `subformUiFolder` instead of `subformComponentId`. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))

### Changed

- In an app run with `studioctl run`, the inbox and log-out links go to localtest's start page. Other Altinn links, such as profile and all forms, are not configured in localtest and show as broken links that say so when clicked. ([#21481](https://github.com/Altinn/altinn-studio/pull/21481))
- `studioctl app upgrade v9` no longer asks you to grant the app owner task-specific actions in `policy.xml`, such as `confirm`, `reject` or an action named after a custom task type. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- `studioctl app upgrade v9` now verifies that the app can use .NET SDK 11.0.100-rc.2 or newer before changing any files. ([#21229](https://github.com/Altinn/altinn-studio/pull/21229))
- `studioctl app upgrade v9` keeps your validation message texts showing: ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
    - renames your texts for built-in validation messages and PDF texts to their v9 keys, such as `DataElementTooLarge` to `validation_errors.file_too_large` and `pdfPreviewText` to `pdf.preview_text`
    - moves a text key your code sets as a validation issue's `Description` to `CustomTextKey`, and removes a description that repeats the text key, also in `CreateValidationIssue` calls
- `studioctl app upgrade v9` adds a PDF service task only for data types with `enablePdfCreation: true`. Apps that leave the flag out, which v8 treats as `true`, stop generating their PDF unless you set it to `true` before upgrading. ([#21518](https://github.com/Altinn/altinn-studio/pull/21518))
- Breaking: `studioctl doctor --json` names the studioctl server checks `server_binary` and `server_state` instead of `appmgr_binary` and `appmgr_state`. Update scripts that look for the old names. ([#21463](https://github.com/Altinn/altinn-studio/pull/21463))
- `studioctl doctor` shows the _Disk_ checks by name, such as _Home_ and _Server state_, without their paths. `studioctl doctor --json` still has the paths, and `studioctl -v doctor` shows those of failing checks. ([#21463](https://github.com/Altinn/altinn-studio/pull/21463))
- studioctl keeps 30 days of logs, so they no longer grow without limit on disk: the studioctl server deletes its older log files when it starts and once a day, and `studioctl run` deletes app logs not written to for 30 days, for all your apps. ([#21435](https://github.com/Altinn/altinn-studio/pull/21435), [#21438](https://github.com/Altinn/altinn-studio/pull/21438))
- `studioctl app upgrade v9` names `HandlerResult` instead of `HookResult` in its to-dos for v8 process hooks, to match the renamed type. ([#21554](https://github.com/Altinn/altinn-studio/pull/21554))
- `studioctl app upgrade v9` cleans up service task UI folders, which v9 shows while the task runs: ([#21563](https://github.com/Altinn/altinn-studio/pull/21563))
    - removes the "Noe gikk galt" page Altinn Studio generated, and the pages of subform PDF tasks and of PDF tasks with a `pdfLayoutName`, which v8 showed only when the task failed
    - adds a to-do for any other page
    - removes a folder left with nothing the app reads
    - gives the PDF tasks it adds no page

### Fixed

- `studioctl app upgrade v9` handles the eFormidling APIs that v9 changed: ([#21009](https://github.com/Altinn/altinn-studio/pull/21009))
    - moves app implementations of `IEFormidlingMetadata` and `IEFormidlingReceivers` to the v9 signatures, which take `IInstanceDataAccessor` instead of `Instance`, so the app builds without changing them by hand
    - reports implementations of and calls to `SendEFormidlingShipment(Instance, ValidAltinnEFormidlingConfiguration)`, which v9 removed
- `studioctl app upgrade v9` lists `using Altinn.App.Core.Internal.Maskinporten` directives among the removed Maskinporten APIs to replace. ([#19188](https://github.com/Altinn/altinn-studio/issues/19188))
- `studioctl app upgrade v9` quotes the `dotnet restore` error when restore fails, instead of a line of dashes or the "Failed to restore" summary. ([#21404](https://github.com/Altinn/altinn-studio/pull/21404))
- Running `studioctl app upgrade v9` again no longer adds a PDF service task, such as `PdfTask_Task_1`, for a data type that had `enablePdfCreation: false`. If 0.1.0-preview.28 or 0.1.0-preview.29 added one, remove it. ([#21518](https://github.com/Altinn/altinn-studio/pull/21518))
- Localtest accepts delegating or revoking the same instance rights more than once, as Access Management does, so a delegated signing task that retries its delegation no longer fails locally. ([#21176](https://github.com/Altinn/altinn-studio/pull/21176))
- Payment, signing and PDF tasks no longer fail to store the file they generate, such as the receipt after the user has paid, in apps upgraded with `studioctl app upgrade v9`. Run it again to fix an upgraded app. ([#21119](https://github.com/Altinn/altinn-studio/pull/21119))
- After `studioctl app upgrade v9`, users could not open an instance, or retry a failed service task, while it was in a PDF or eFormidling service task the upgrade added, if `policy.xml` gave them read or write only in specific tasks. The upgrade now extends those rules. ([#21207](https://github.com/Altinn/altinn-studio/pull/21207))

## [0.1.0-preview.29] - 2026-10-14

### Added

- The OpenTelemetry collector in `studioctl env up --monitoring` also accepts OTLP over HTTP, on port 4318. ([#21114](https://github.com/Altinn/altinn-studio/pull/21114))
- `studioctl app upgrade v9` ports more app code to v9:
    - deletes `IPdfFormatter` implementations that leave the PDF unchanged and points out the rest ([#19785](https://github.com/Altinn/altinn-studio/issues/19785))
    - removes the `Async` suffix from app code that implements or calls renamed app library methods, such as `GetAppOptionsAsync`, and lists calls it cannot verify ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))
    - moves `IProcessExclusiveGateway` implementations off the removed three-parameter `FilterAsync` ([#19782](https://github.com/Altinn/altinn-studio/issues/19782))

### Changed

- `studioctl app upgrade v9` moves apps and Docker images to .NET 11, including older v9 previews, and updates packages to `9.0.0-preview.8` or later while preserving newer versions. Automatic framework migration requires a single, explicit, unconditional `TargetFramework` in the app’s project file. Inherited and other unsupported framework configurations require manual changes. ([#21167](https://github.com/Altinn/altinn-studio/pull/21167))
- `studioctl app upgrade v9` removes unsupported summary flags and summary title bindings from component layouts, while keeping supported settings such as Payment receipt rendering. ([#21141](https://github.com/Altinn/altinn-studio/pull/21141))
- `studioctl app upgrade v9` removes unsupported `required` and `readOnly` properties from known components. It preserves `minNumberOfAttachments` and `minCount`; conflicts with `required` produce a TODO asking you to verify the minimum. ([#16618](https://github.com/Altinn/altinn-studio/issues/16618))
- `studioctl env up --monitoring` now runs VictoriaMetrics, VictoriaTraces and VictoriaLogs, with Grafana 12.4: ([#20578](https://github.com/Altinn/altinn-studio/pull/20578))
    - metrics keep their OpenTelemetry names, such as `http.server.request.duration`
    - `STUDIOCTL_IMAGE_VICTORIA_METRICS`, `_TRACES` and `_LOGS` replace the Tempo, Mimir and Loki variables
    - dashboards built locally work in the shared Altinn Studio Grafana, with `deployment.environment.name` set to `local` ([#21114](https://github.com/Altinn/altinn-studio/pull/21114))
    - traces link to their logs and to request metrics
    - starting needs network access

### Fixed

- `studioctl app upgrade` no longer adds a byte order mark to the project files it rewrites, and removes an existing one. ([#21167](https://github.com/Altinn/altinn-studio/pull/21167))
- The App dashboard in `studioctl env up --monitoring`: ([#20578](https://github.com/Altinn/altinn-studio/pull/20578))
    - _Feil_ shows one total of server errors instead of one value per endpoint with an "SMS" unit
    - panels show "No data" instead of 0 when the app does not report the metric
- The _App_ and _ASP.NET Core_ dashboards in `studioctl env up --monitoring`: ([#21194](https://github.com/Altinn/altinn-studio/pull/21194))
    - count an app's first forms, errors and requests, such as a single 500 or one completed form, which showed as 0 or "No data"
    - _Errors Rate_ counts each request once, so fast errors are no longer overstated
    - _Feil_ shows 0 when the app has no server errors
- `studioctl app upgrade v9` renames every call to an app's own `Analyse` method on an `IFileAnalyser` implementation, even when the call is in a different file from the class. Some were left unchanged, and the app then failed to build. ([#21047](https://github.com/Altinn/altinn-studio/pull/21047))

## [0.1.0-preview.28] - 2026-10-07

### Added

- `studioctl app upgrade v9` enables implicit usings in the project file and adds `Altinn.App.Core.Features` as a global using, so app code no longer needs `using` directives for the most common namespaces. The `using` directives this makes redundant are removed from the app's C# files, except the generated data models under `models/`, which Studio regenerates. Converted legacy rules are generated without them.
- `studioctl app upgrade v9` renames the model argument of the `IAppResources` methods `GetModelJsonSchema`, `GetXsdSchema` and `GetPrefillJson` where a call passes it by name, since v9 names the parameter `dataTypeId`.
- `studioctl app upgrade v9` reports references to the app library's service classes that are internal in v9, such as `AppResourcesSI`, `AppMetadata`, `DataClient` and `PdfService`, and names the interface to inject instead of each one.
- `studioctl app upgrade v9` rewrites awaited `IAppMetadata` reads to the v9 properties: `GetApplicationMetadata()` to `ApplicationMetadata`, `GetApplicationXACMLPolicy()` to `XacmlPolicy` and `GetApplicationBPMNProcess()` to `ProcessDefinition`.
- `studioctl app upgrade v9` reports code that injects `IFeatureManager` or calls `AddFeatureManagement()`, which the v9 app libraries no longer register, reads of the removed `AppSettings.AppBasePath` and folder settings, and references to the `FrontendFeatures` and `Altinn.App.Core.Internal.Language.ApplicationLanguage` classes, which are internal in v9 as well, with what to use instead.
- `studioctl app upgrade v9` points out `AppSettings` keys in the appsettings files that v9 no longer reads, and app files and folders whose names differ only in case from the names v9 reads, since v9 matches names case-sensitively on every operating system.
- `studioctl app upgrade v9` removes `GeneralSettings:HostName` from the appsettings files, such as the old localtest host `altinn3local.no`. The platform sets the host name for a deployed app, and studioctl for a local run. ([#16308](https://github.com/Altinn/altinn-studio/issues/16308))
- `studioctl app upgrade v9` renames the misspelled `allowedContributers` to `allowedContributors` on data types in `config/applicationmetadata.json`. ([#20846](https://github.com/Altinn/altinn-studio/pull/20846))
- `studioctl app upgrade v9` points `$schema` in the app's JSON files at the schemas on `https://altinn.studio/designer/app-dist`, at the same version as the Altinn.App packages.

### Changed

- `studioctl app upgrade v9` prepares apps for the new "Må fylles ut" and "Valgfritt" field markers: it removes `form_filler.required_label` overrides that only repeated the old `*`, removes the retired `form_filler.required_description` text, and drops `labelSettings.optionalIndicator: true` from layouts, since it is now the default. A custom required label is kept and reported. ([#16612](https://github.com/Altinn/altinn-studio/issues/16612))
- The PDF and eFormidling service tasks that `studioctl app upgrade v9` adds to the process are named "Lag PDF" and "Send med eFormidling", the names Studio gives new tasks of those types.

### Fixed

- Canceling a request to a locally running app no longer breaks the shared connection and causes other requests to fail with HTTP 502. ([#20970](https://github.com/Altinn/altinn-studio/pull/20970))
- `studioctl app upgrade v9` moves projects that reference the app, such as a test project, to .NET 10 too, so the solution no longer fails to build with `NU1201`. Run the upgrade again to fix an app already upgraded. ([#19421](https://github.com/Altinn/altinn-studio/issues/19421))
- `studioctl app upgrade v9` no longer stops with a folder collision when a subform's layout set also lists a task in `layout-sets.json`. Sets used by a Subform component or marked `"type": "subform"` keep their own folder, since v9 does not bind subforms to tasks. A task that only such a set lists gets a TODO.
- `studioctl app upgrade v9` and `studioctl app upgrade frontend-v4` now convert `saveWhileTyping` values set to `true` or `false`, which the frontend has ignored since v4. `true` is removed, and `false` becomes 4000 milliseconds, with a warning.
- `studioctl app upgrade v9` keeps custom PDF layouts (`pdfLayoutName`) when it replaces `enablePdfCreation` with a PDF service task. The PDF service task gets its own layout set with the PDF layout, and legacy `Summary` components become `Summary2`. When this cannot be done automatically, the upgrade reports a TODO and keeps `enablePdfCreation` until it is run again.
- Apps whose data types leave out `enablePdfCreation`, which v8 treats as `true`, keep generating their PDF after `studioctl app upgrade v9`, which now adds a PDF service task for them too. ([#20973](https://github.com/Altinn/altinn-studio/pull/20973))

## [0.1.0-preview.27] - 2026-09-23

### Added

- `studioctl self upgrade` runs the same update as `studioctl self update`, so either name works.
- `studioctl agent skills` now distributes an Altinn Studio app-development skill and installs it for Codex, Claude Code, repository-local harnesses, or an explicit skills directory. Installing synchronizes the named skill with the version packaged by studioctl, replacing an existing copy at that skill path when it differs.
- `studioctl app upgrade v9` adds `Invalid` wherever a validation-type list explicitly includes `Schema`, preserving validation of input that cannot be saved after the two types are separated in v9.
- `studioctl app upgrade v9` lists the Maskinporten scopes your app needs, and where to grant them.
- `studioctl doctor` shows whether a local Maskinporten client is configured.

### Changed

- `studioctl app upgrade v9` now applies all layout changes together, so each layout file is read and written only once and keeps its original byte order mark, line endings and trailing newline.
- Maskinporten guidance in `studioctl app upgrade v9` says that scopes are needed both in Studio and on the client you use locally.

### Fixed

- `studioctl app upgrade v9` converts primitive calculation rules without the previous shared-function parameter limit, preserves arithmetic grouping, missing-input guards, early returns and JavaScript rounding, and writes their results through the v9 data-model API. Package removal also recognizes package names regardless of letter case.
- `studioctl app run` on macOS 27 no longer times out with "no matching app metadata endpoint was discovered". The app port discovery no longer relies on `netstat`, which stopped listing TCP sockets in that release.
- Installing `studioctl` on a new machine no longer requires Docker or another container runtime. Legacy data migrations are recorded as already satisfied on a fresh installation and still run normally during updates.
- `studioctl self update` no longer requires Podman or Docker to be running while it applies installation migrations.
- `studioctl app upgrade v9` can be safely run again after the project has moved to v9. Layout and legacy-rule migrations no longer duplicate successful changes.
- When a legacy conditional-rendering rule cannot be converted, all other layout changes are completed first. The affected layout gets a detailed manual-conversion marker, the upgrade reports a `TODO`, and its `RuleConfiguration.json` and `RuleHandler.js` are kept for reference. A later run recognizes the marker instead of failing on the intentionally invalid JSON.
- Conflicting layout bindings now produce TODOs without preventing other layouts from being upgraded. JSON comments are preserved while layouts are migrated, including comments on removed properties. Legacy rule files remain available when their layouts need manual work.
- When multiple legacy layout sets map to the same task folder, the upgrade now leaves `layout-sets.json` and the source folders untouched and reports how to resolve the collision instead of starting a partial migration.
- `studioctl app upgrade v9` no longer tells apps keeping the external `Altinn.ApiClients.Maskinporten` package to avoid a configuration section named `MaskinportenSettings` - that advice was stale, and the section name is safe to use again.

## [0.1.0-preview.26] - 2026-09-18

### Added

- `studioctl app upgrade v9` now adds the new `cancellationToken` parameter to your app's own `IPaymentProcessor` implementations (`StartPayment`, `TerminatePayment` and `GetPaymentStatus`) and `IOrderDetailsCalculator` implementations (`CalculateOrderDetails`), so they satisfy the v9 interfaces again. Each change is listed, with a reminder to forward the token to the calls the implementation makes. Existing uses of the `cancellationToken` name, shared interface signatures, partial methods, delegate uses and ambiguous matches are reported as TODOs for manual updating.
- `studioctl app maskinporten set|show|remove` stores the Maskinporten client an app uses when it runs locally - for testing a real integration, such as a Fiks Arkiv shipment against the Fiks test environment, with a real client. studioctl provisions the stored client to the app the way Studio does when the app is deployed, so the app never reads Maskinporten credentials from its own configuration and there is no configuration section to get right. Run `set` on its own and it asks for the three values one by one - the Maskinporten environment, the client id, and the key typed or pasted without echo, as the base64-encoded JWK or the JWK JSON as Maskinporten shows it - so you need the values, not the JSON structure. A key it cannot use is explained and asked for again, and an empty answer cancels. Or give it the client as JSON from a file or standard input: the provisioned `maskinporten-settings.json` format, the bare credentials, a section written for the `Altinn.ApiClients.Maskinporten` package, or a section pasted straight out of a v8 app's appsettings file together with its name. The private key is stored readable by you only and is never printed; `show` prints the client id, the Maskinporten environment and the key id. A running app picks up a stored client without a restart.

### Changed

- `studioctl app upgrade v9` now converts `mapping` to expression-based `queryParameters` for instantiation buttons and `refetchDependencies` for payment details. Instantiating legacy buttons become `InstantiationButton` components; other buttons lose their unused `mapping` setting. The unused `save` and `submit` button modes are removed.
- `studioctl env up` now starts the newest localtest build and the PDF and workflow engine builds deployed to tt02, instead of versions frozen into each studioctl release, so a platform change reaches your machine without waiting for one. It checks for a newer build every time it starts the environment; an environment that is already running keeps the build it started with until you stop and start it again. If the registry cannot be reached, it starts on the images you already have.
- Updating deletes the image override file from your studioctl directory. It is no longer read, and `STUDIOCTL_IMAGE_LOCALTEST`, `STUDIOCTL_IMAGE_PDF3` and `STUDIOCTL_IMAGE_WORKFLOW_ENGINE` run a specific build for one session instead.
- `studioctl env status` and `studioctl doctor` show the image each container runs and which build it is. Quote that build when reporting a problem: the tags that follow tt02 move whenever a new build is deployed, so the tag alone no longer identifies it.
- `studioctl app run` and `studioctl app env` tell the app where its secrets are and what each file in that directory is called, which is how a stored Maskinporten client reaches it. studioctl sets the same `RUNTIME_APP_SECRETS_DIR`, `RUNTIME_APP_SECRETS_MASKINPORTEN_FILENAME` and `RUNTIME_APP_SECRETS_APPCODES_FILENAME` variables the platform sets for a deployed app, so a local run is told what a deployed app is told: in the app's environment for a native run, pointing at the read-only `/mnt/app-secrets` mount for a container run, and printed by `studioctl app env` for an app started from an IDE. Every run has the directory and all three variables, whether or not you have stored anything there: studioctl creates the directory, readable by you alone, before the app starts, and a run that cannot create it stops and says why instead of starting an app that has been told about a directory that is not there. When a client is stored, `app run` names it under the app's address. A container run now runs the app as your user, the way the localtest containers run, so it can read the mounted client on a Linux host or under rootless Podman where the image's own user could not; its data-protection keys persist under the studioctl home, mounted at `/mnt/keys` as the platform mounts them for a deployed app.
- `studioctl app run` and `studioctl app env` now provision the app's development callback verification code as a file in the app's secrets directory, the same file a deployed app reads its codes from, instead of passing it as `AppCodes__...` environment variables. This matches how the v9 app libraries read these codes, so an app built on them needs this version of studioctl to start locally; an older studioctl leaves the app refusing to start with a message about the missing workflow engine callback code. Nothing about running an app changes otherwise, and the code is written only when it is not already in place.
- Localtest now uses the test data bundled with its own image, so the test data always matches the localtest version you are running. Installing or updating no longer places a copy of the test data on your machine, and **deletes the existing copy in your studioctl data directory**, including any users, parties or roles you had changed or added there. `studioctl self update` prints the directory it removed. Edits in that copy were only ever half-preserved across updates — a file the release also shipped was silently overwritten, while a file you added survived — so back up anything you want to keep before updating. To define your own test users from now on, add them to your app in `App/wwwroot/testData.json`, where they are version-controlled with the app and shared with everyone working on it.
- `studioctl app upgrade v9` reports the Maskinporten configuration that v9 removed. A `MaskinportenSettings` section in an appsettings file is no longer read by the app libraries, so the upgrade points out the ones it finds and explains that they can be deleted - except a section configuring the external `Altinn.ApiClients.Maskinporten` package, which that package still reads and which is left alone. Calls to `ConfigureMaskinportenClient` and `WithMaskinportenConfig` are reported too: both methods are gone in v9, so those call sites will not compile, and the upgrade explains the two ways forward (declare the scope on the provisioned client, or move the integration onto a client of your own) rather than rewriting them. The settings step reports the sections those calls named, and the default `MaskinportenSettings` section, as the configuration v9 no longer reads - paste one into `studioctl app maskinporten set` if it is the client you use locally, then delete it - and separately points out objects that look like leftover credentials for the built-in client but that nothing binds.
- `studioctl app upgrade v9` checks generated type names against the upgraded app's dependencies before shortening them or adding `using` directives. This avoids name conflicts introduced by the new SDK or framework. Names stay qualified when target analysis is unavailable, the app uses conditional compilation, or a shorter name cannot be verified in both Debug and Release. When generated names need cleanup, dependency restores and analysis of both Debug and Release add time to the upgrade. The upgrade still completes when this optional cleanup is unavailable.

### Fixed

- `studioctl app upgrade v9` now recommends the supported service-task results: success advances the process, while waiting for an external outcome uses pipeline polling or mailbox replies.
- `studioctl app upgrade v9` preserves your C# files' indentation and line endings when simplifying generated type names.

## [0.1.0-preview.25] - 2026-09-14

### Added

- The bundled workflow engine now protects your app from a failure storm. When a large share of one app's workflows are failing and retrying, the engine parks the rest for a while rather than keep calling an app that cannot answer, and releases them gradually as it recovers. The workflow engine dashboard gains a "Throttled namespaces" panel showing the state of each parked app, with controls to park or release one by hand. Tripping it locally takes at least 50 failing workflows for the same app, so ordinary development will not run into it.

### Fixed

- The workflow engine dashboard shows how long work actually took. "Execution started" was always blank, and the durations on cards and chains counted the time a workflow spent queued as though it were processing time; they now report the most recent attempt. The Processing counter in a step's details also ticks while the step runs.

## [0.1.0-preview.24] - 2026-09-14

### Added

- `studioctl app upgrade` accepts `--json`, which prints the upgrade result as JSON instead of the rendered report, like the other `--json` flags. The output holds the exit code, the message and error text, and every step with its messages, so tooling such as Altinn Studio can read the outcome without parsing the rendered table.
- `studioctl app upgrade v9` now rewrites the removed `IText` interface to `IAppResources.GetTexts(org, app, language)` - the same method under its v9 name. A field, parameter or property typed `IText` is retyped to `IAppResources`, and the `.GetText(..)` call reached through it is renamed to `.GetTexts(..)`. A class implementing `IText` directly, or a direct reference to the concrete `TextClient` type, has no mechanical fix and is reported instead.
- `studioctl app upgrade v9` now reports (rather than staying silent about) two more removed APIs that need manual porting: `IAppResources.GetApplication()`/`GetApplicationXACMLPolicy()`/`GetApplicationBPMNProcess()` (replaced by the asynchronous `IAppMetadata.GetApplicationMetadata()`/`GetApplicationXACMLPolicy()`/`GetApplicationBPMNProcess()`), and the two `IDataClient.UpdateBinaryData` overloads that took an `HttpRequest` and separate `org`/`app` strings (replaced by the overload taking an `InstanceIdentifier` and a `Stream`).

### Changed

- `studioctl app upgrade v9` removes `moveToNextTask` from the Fiks Arkiv `successHandling` and `errorHandling` settings in your appsettings files. A Fiks Arkiv task in v9 always moves the process on once the archiving is decided, so the setting no longer exists; left in place it would be ignored without notice. Where it was `false`, the upgrade reports a TODO explaining what changes: a success that used to leave the instance on the task now moves on with the success action, and a rejection that used to fail the task now moves on with the error action, `reject` by default. The upgrade also reports a TODO for a Fiks Arkiv task that is not followed by an exclusive gateway, since the v9 app refuses to start until one separates a confirmed archiving from a rejected one.

### Fixed

- `studioctl app upgrade v9` no longer fails immediately with `Upgrade output writer is not configured.` This broke every v9 upgrade in 0.1.0-preview.23. The compilation the upgrade runs for exact API detection now reports as its own `Semantic analysis` step, marked OK when the app compiled and WARN with the reason when the upgrade falls back to syntax-based detection.

## [0.1.0-preview.23] - 2026-09-04

### Added

- `studioctl app upgrade v9` warns about the eFormidling client changes it cannot rewrite: `Altinn.EFormidlingClient.Extensions`, which has no replacement namespace; the `IEFormidlingClient` endpoints v9 removed, and the models that went with them; the status types now nested inside `Statuses`; the arkivmelding properties that became lists; the renamed Standard Business Document `Arkivmelding`; and references the namespace rewrite cannot reach — an aliased `using X = Altinn.Common.EFormidlingClient;`, one written with `global::`, or a name written out in full — since it only rewrites plain `using` directives matched by name. Each is reported separately, with the fix to apply.

### Changed

- Localtest now provides the storage endpoint v9 apps use to commit an instance's data, process state and events in one request. The localtest front page links to the workflow engine control panel.
- Report a TODO in `studioctl app upgrade v9` when a layout set in `layout-sets.json` has no `dataType`, so `defaultDataType` is not migrated into `Settings.json` without notice. Connect the datamodel in the process editor after upgrade.
- `studioctl app upgrade v9` now renames the SDK's misspelled C# API names to their corrected v9 US English spellings in your app code: the `OrganisationNumber`/`OrganisationOrPersonIdentifier` family becomes `OrganizationNumber`/`OrganizationOrPersonIdentifier` (with the Maskinporten `Organisation` properties), `IFileAnalyser`/`IFileAnalyserFactory` become `IFileAnalyzer`/`IFileAnalyzerFactory` with `Analyse` implementations renamed to `Analyze`, the `Features.FileAnalyzis` namespace becomes `Features.FileAnalysis`, and `InstansiationInstance` becomes `InstantiationInstance`. Only C# names and the OpenTelemetry contract change — routes and JSON payload keys keep their shipped spelling. The telemetry renames are deliberate and cannot be migrated by studioctl, because the affected state lives in your monitoring systems: the span `FileAnalysis.Analyse` is now `FileAnalysis.Analyze`, and the attribute keys `organisation.name`, `organisation.number` and `organisation.systemuser.id` are now spelled `organization.*` — update dashboards and alerts that key on them before upgrading. Names your app plausibly owns itself (such as an `OrganisationNumber` property on your own form model) are only renamed when they provably refer to the SDK, and every rewrite is listed in the upgrade output.
- `studioctl app upgrade v9` renames the datepicker validation text keys in your app's own text resources: an override of `date_picker.min_date_exeeded` or `date_picker.max_date_exeeded` in `resource.*.json` is moved to the corrected v9 key (`…_exceeded`), so your customized message keeps applying instead of silently falling back to the built-in text.
- `studioctl app upgrade v9` is clearer about what is left for you to do. All steps that leave manual work now print `TODO`, and sometimes alongside `WARN` lines explaining why
- `studioctl app upgrade v9` now compiles the app against its current (v8) packages before touching anything, so the C# checks and rewrites work from exact type information instead of name matching. What you will notice: warnings no longer fire on your app's own types that happen to share a name with an SDK type (for example your own `ServiceTaskErrorHandling`); removed APIs are found in every spelling, including aliased and fully qualified uses; and `WithData` calls whose argument the upgrade previously could not classify — asking you to finish the rewrite by hand — are now rewritten automatically when the type is provable. The compilation adds some time to the upgrade (a few seconds with a warm package cache) and its duration is printed. When the app cannot be compiled — it did not build before the upgrade either, the SDK the app targets is not installed, or you are offline — the upgrade says so and runs exactly as before, with the previous name-based checks.
- `studioctl app upgrade v9` reports the app owner's required policy rights more accurately. It no longer asks for `pay` or `sign` on payment and signing tasks, which are already covered by `write`. It now grants `delete` when the app deletes its instances at process end, and points out a missing `reject` right for any task that can be rejected.
- `studioctl app upgrade v9` now replaces the retired `FileUploadWithTag` layout component with `FileUpload`, retaining its configured options so tagged attachments continue to work.
- `studioctl app upgrade v9` renames legacy snake_case data model and text resource bindings on OrganizationLookup, PersonLookup, and RepeatingGroup components to their supported camelCase names.
- `studioctl app upgrade v9` converts the two layout properties v9 removes from the components that fetch options or data lists. `mapping` becomes `queryParameters` holding `["dataModel", "<field>"]` expressions on `Checkboxes`, `Dropdown`, `FileUploadWithTag`, `Likert`, `List`, `MultipleSelect`, `Option` and `RadioButtons`, and `bindingToShowInSummary` on `List` becomes `summaryBinding`, naming the key in `dataModelBindings` instead of repeating the field. Repeating group row markers (`[{0}]`) are dropped, because an expression already resolves relative to the row it is rendered in. Anything the upgrade cannot decide for you — a query parameter name that is already taken, or a summary field no data model binding points at — is left in place and reported. `mapping` on `Button`, `InstantiationButton` and `PaymentDetails` is untouched: it is prefill and refetch configuration there, and v9 still supports it.
- `studioctl app upgrade v9` now removes an explicit `Microsoft.Extensions.Logging.Debug` package reference, which fails to build on .NET 10 because the debug logger it provides is already built into the framework.
- `studioctl app upgrade v9` rewrites the eFormidling client namespaces, which moved into `Altinn.App.Core` in v9: `Altinn.Common.EFormidlingClient` becomes `Altinn.App.Core.EFormidling.Interface`, and its `.Configuration`, `.Models` and `.Models.SBD` namespaces become the matching ones under `Altinn.App.Core.EFormidling`. For most apps this is a single `using` in the file implementing `IEFormidlingReceivers`.
- Installing or updating studioctl now deletes the local workflow-engine database once. The app runtime changed how it hands process transitions to the workflow engine, so workflows started by earlier versions can no longer be resumed and would fail on their next step. Localtest instances and their data are kept; instances left mid-transition continue from the process step that was last saved. Run `studioctl env reset` if you also want to start from empty instance data.

### Fixed

- Localtest no longer stops answering on the host bridge after a client aborts a request.
- The workflow engine dashboard shows why a waiting step is deferred, keeps its horizontal scroll position while cards update, and reports the HTTP status of a failed app callback instead of a generic error.
- `studioctl env up` now waits for the workflow engine to actually be able to serve requests before reporting that the environment has started. It previously returned around 0.8 seconds early, and instantiating an app inside that window failed with "Instance initialization failed" and left an unusable instance behind.
- `studioctl app upgrade` no longer fails when the upgrade completed but left steps for you to finish by hand.
- `studioctl app upgrade v9` no longer adds a byte order mark to layout files that did not have one, and keeps Norwegian characters as they are instead of rewriting every "æ", "ø" and "å" as an escape sequence. Both turned a two-line migration into a diff across the whole file. Layout files containing comments are now left untouched and reported, rather than silently losing the comments to the rewrite.

## [0.1.0-preview.22] - 2026-08-18

### Added

- Allow CI jobs to reuse prebuilt development images by setting `STUDIOCTL_PREBUILT_DEV_IMAGES=true` together with `STUDIOCTL_INTERNAL_DEV=true`. `studioctl env up` now requires the expected local image tags in this mode instead of rebuilding or pulling other images.
- Added option --allow-dirty to upgrade script. `studioctl app upgrade --allow-dirty` allows updating when the repository contains modified or untracked files.

### Changed

- `studioctl app upgrade v9` removes the unsupported `xl` component-grid setting from layout files.
- End every `studioctl app upgrade` with the same closing advice, whichever migration you run. The v4 upgrade previously ended without any, and the v8 upgrade worded its own differently.
- Improve the output of `studioctl app upgrade` for v9 migrations. We print one line per result, naming the migration step it came from and labeling what it means: `OK` (migration applied), `SKIP` (not needed for this app), `INFO` (neutral information), `WARN` (worth a look), `TODO` (you have to do this manually) and `FAIL` (the step could not complete). Each label has its own color. The `TODO` and `FAIL` are the lines to act on.
- Rewrite legacy Datepicker `format` values (`DD.MM.YYYY`, `DD/MM/YYYY`, `YYYY-MM-DD`) to their supported equivalents (`dd.MM.yyyy`, `dd/MM/yyyy`, `yyyy-MM-dd`) in layout files when running `studioctl app upgrade v9`.
- `studioctl app upgrade v9` automatically adds `timeStamp: true` to `Datepicker` components that do not set the property. This preserves existing full timestamp values after the Datepicker default changes to date-only in v9.

### Fixed

- `studioctl env up` now starts a workflow engine that matches the v9 app libraries. The pinned engine image predated a change to the app callback contract, so an app on `Altinn.App.Api`/`Altinn.App.Core` `9.0.0-preview.4` failed as soon as an instance was created, with `AppCommand failed with client error BadRequest` and a complaint about a missing `executionReferenceTime` property. Apps on earlier v9 previews were unaffected and stay working.
- Relax rules for validating Altinn.App.Api and Altinn.App.Core nuget versions to allow missing Core reference and range versions `8.*`, `[8.11.3]` and `[8.0,9.0)`

## [0.1.0-preview.21] - 2026-08-11

### Added

- Warn in `studioctl app upgrade v9` about uses of the Altinn Events receive stack removed in v9: `IEventHandler` implementations, `IEventsSubscription` and `IEventSecretCodeProvider`, along with the built-in handlers, resolver and clients behind them. Apps no longer expose the `/api/v1/eventsreceiver` endpoint, so these are never invoked; the warning explains what to move to instead (a workflow-engine service task for self-addressed reminder events, or a purpose-built endpoint for genuine inbound events). Publishing app events through `IEventsClient` is unaffected and not reported.
- Auto-migrate the `PlatformHttpException` changes in `studioctl app upgrade v9`: rename `PlatformHttpException.CreateAsync(...)` to `Create(...)`, and rewrite constructor calls that built a throwaway `HttpResponseMessage` just to carry a status code into the v9 constructor that takes the status code directly. Every rewrite is listed for review, and any constructor call whose response argument cannot be identified is reported for you to finish by hand.
- Warn in `studioctl app upgrade v9` about uses of `PlatformHttpException.Response` that the v9 response snapshot cannot satisfy. Reading `Response.StatusCode` is unaffected and is not reported. This includes a warning for apps that read the property by reflection and cast it to `HttpResponseMessage`, which keeps compiling but silently stops finding the status code.
- Warn in `studioctl app upgrade v9` when an app supplies its own Maskinporten credentials in a configuration section named `MaskinportenSettings`. That section now belongs to the Maskinporten client every v9 app has, which Studio sets up automatically at deploy time — and because those provisioned settings are applied on top of `appsettings.json` and combined key by key, an app supplying its own `clientId`, `jwk` or `jwkBase64` there ends up with credentials belonging to neither client, which Maskinporten rejects. This applies whether the settings were meant for the external Maskinporten package or the built-in client. Nothing fails locally or at startup, so it is easy to miss without the warning. A section with only `authority` is fine, and `appsettings.Development.json` is reported without failing the upgrade, since deployed environments never load it.
- Warn in `studioctl app upgrade v9` about the obsolete Maskinporten types removed in v9 (`IMaskinportenTokenProvider`, `MaskinportenJwkTokenProvider`, `AddMaskinportenJwkTokenProvider`, `IX509CertificateProvider`), pointing at the built-in `IMaskinportenClient` that replaces them.
- Warn in `studioctl app upgrade v9` about the eFormidling status check handlers, both removed in v9 — `EformidlingStatusCheckEventHandler` and `EformidlingStatusCheckEventHandler2`. The warning explains that nothing takes their place, because the v9 eFormidling service task waits for the delivery confirmation itself, and points at `AddEFormidling().WithMetadata<T>()` for the registration.
- Report in `studioctl app upgrade v9` when an app uses the external `Altinn.ApiClients.Maskinporten` package, which v9 no longer supplies. Apps that declare the package themselves are told they can keep it and simply pointed at the built-in client; apps that relied on it arriving with `Altinn.App.Core` are told their build will break and given both ways out.
- Warn in `studioctl app upgrade v9` when an app calls `ConfigureMaskinportenClient` with its own configuration section or a custom lambda. In v9 that takes over a client the app no longer owns alone: Studio provisions its credentials at deploy time and the workflow engine mints the app's service owner tokens through it, so redirecting it means the provisioned credentials are never read, and process transitions fail once deployed. Binding to the standard `MaskinportenSettings` section remains unchanged and is not reported.

### Changed

- Rename `Header` layout components (and summary `componentType` refs) to `Heading` when running `studioctl app upgrade v9`.
- `studioctl app upgrade v9` rewrites the eFormidling registration in the app's C# code: `AddEFormidlingServices<TM>(config)` and `AddEFormidlingServices<TM, TR>(config)`, and the `AddEFormidlingServices2` forms of both, become `AddEFormidling().WithMetadata<TM>()`, with `.WithReceivers<TR>()` added only where the app supplies its own receivers. The `IConfiguration` argument is dropped, and the upgrade says so — eFormidling now reads its `EFormidlingClientSettings` section from the app's configuration directly. A registration written as a static call rather than `services.AddEFormidlingServices<..>(config)` is reported for you to change by hand.

## [0.1.0-preview.20] - 2026-08-07

### Added

- Accept Studio repository URLs, with or without `.git`, in `studioctl app clone` and select the environment from the URL.

### Changed

- Wait up to 30 seconds for an app to become reachable through Localtest when using `studioctl run`; use `--startup-timeout` to choose a different limit.
- `studioctl app upgrade v9` is firmer about a feedback task behind an **eFormidling** service task: it now says the task must be removed, rather than that it may be redundant. The v9 eFormidling service task waits for the delivery confirmation itself, and the Altinn Events reminder that used to move the process past the feedback task is gone — so leaving it in place strands instances there indefinitely. A feedback task behind any other service task still reports as a judgment call.

### Fixed

- Explain access errors during `studioctl app upgrade`
- Explain whether app endpoint discovery or Localtest Storage was still incomplete when `studioctl run` reaches its startup timeout.
- Detect apps started directly with `dotnet run` sooner by checking process endpoints every five seconds while retaining the ten-second container check interval.
- Discover apps launched by `studioctl run` from their registered process without relying on process-name or command-line matching.

## [0.1.0-preview.19] - 2026-08-06

### Added

- Auto-migrate the Correspondence APIs removed in v9 in `studioctl app upgrade v9`: drop the builder calls and properties v8 already discarded, rename `CustomRecipient` to the `CustomRecipients` list, rename the removed builder step interface, wrap a byte payload passed to `WithData` in a `MemoryStream`, and replace the two superseded payload constructors with `CorrespondenceAuthenticationMethod`. Every rewrite is listed for review.
- Warn in `studioctl app upgrade v9` about the Correspondence changes that have no mechanical fix — the recipient-override methods, the wrapper-based recipient list, and `IsReserved` — plus anything the auto-migration could not rewrite safely.

### Changed

- Update the workflow-engine image used by `studioctl env up` to a version with durable-yield support: service tasks can wait for external outcomes (for example a delivery confirmation) without occupying a worker or being treated as failures.
- Refuse to start `studioctl app upgrade` when the git repository has local changes, so the upgrade lands as one clean reviewable changeset.
- Rename `OrganizationLookup` components and their data model bindings to `OrganizationLookup` when running `studioctl app upgrade v9`.
- Stage every change from `studioctl app upgrade` in one `git add -A` pass once the upgrade is done. Previously, some migration steps staged their changes, while others did not.
- Point `studioctl app upgrade v9` removed-API warnings at the offending call rather than the start of the enclosing expression.
- Remove redundant `showBackButton: true` properties from `NavigationButtons` components during `studioctl app upgrade v9`, while preserving explicit `false` values.

### Fixed

- Keep subforms identifiable when running `studioctl app upgrade v9`.
- Prefer the latest stable v9 app packages in `studioctl app upgrade v9`, falling back to the latest preview until a stable version is available.

## [0.1.0-preview.18] - 2026-07-24

### Added

- Handle the v9 C# breaking changes in `studioctl app upgrade v9`: auto-fix package-version floors (NU1605), the `IServiceTask` namespace move, and the `IEFormidlingReceivers.GetEFormidlingReceivers` signature; warn (exit code `3`) about removed APIs that need manual porting — the legacy task event interfaces (`IProcessTaskStart`/`End`/`Abandon`, `ITaskEvents`), the reworked `ServiceTaskResult` factories, and legacy eFormidling code.
- Warn in `studioctl app upgrade v9` about `feedback` tasks placed directly after a service task in the BPMN process. In v9 the process waits on the service task itself, so such feedback tasks are usually a leftover v8 waiting pattern that should be reviewed and removed manually.

## [0.1.0-preview.17] - 2026-07-23

### Added

- Notify when a newer `studioctl` release is available. The check runs at most once every few hours, caches its result under the studioctl home directory, and prints a hint to run `studioctl self update`. It is skipped in CI, for non-interactive output, and can be disabled with `STUDIOCTL_NO_UPDATE_CHECK=1`.

### Changed

- Update workflow-engine image.

## [0.1.0-preview.16] - 2026-07-02

### Changed

- Show the resolved target version during `studioctl self update` and skip the update when already on the newest version, instead of reinstalling and restarting the local environment.

## [0.1.0-preview.15] - 2026-07-01

### Changed

- Color the `studioctl env` progress footer by status: the ready count is green when all resources are ready, yellow when some are, and red when none are; the failed count is dimmed when zero and red otherwise.

### Fixed

- Update `studioctl app upgrade v9` to rewrite the app `Dockerfile` .NET base images to match the upgraded target framework (`net10.0`).

## [0.1.0-preview.14] - 2026-06-08

### Changed

- Update localtest PDF worker image.

## [0.1.0-preview.13] - 2026-06-05

### Added

- Add `studioctl app env` for printing the local app harness environment, with `--json` output for app startup integration.

### Fixed

- Update `studioctl app upgrade v9` to target `net10.0` and resolve v9 app package versions from configured NuGet sources.
- Update `studioctl app upgrade v9` to replace legacy IIS Express launch settings with the standard `App` project launch profile.

## [0.1.0-preview.12] - 2026-06-04

### Added

- Show resolved container runtime client/server versions in `studioctl doctor`.

### Changed

- Update localtest and workflow-engine images.

### Fixed

- Ignore stale Podman container health status when no healthcheck command is configured.
- Warn in `studioctl doctor` when the Podman CLI client/server versions differ.
- Run localtest PDF and workflow-engine service containers with their image default user to avoid Podman `keep-id` group mapping failures on macOS.

## [0.1.0-preview.11] - 2026-05-29

### Added

- Add `apps search` for discovering app repositories in Altinn Studio.

### Fixed

- Support starting localtest with rootless Podman setups where the host user has a large domain UID/GID outside the default subordinate ID mapping.
- Relabel localtest bind mounts on SELinux-enabled Podman setups so containers can read generated resources.

## [0.1.0-preview.10] - 2026-05-22

### Changed

- Update localtest image.

### Fixed

- Fix Windows PowerShell installer architecture detection.
- Make Windows installs fall back to the default location when no usable interactive prompt is available.
- Support `studioctl self update` and `studioctl self uninstall` on Windows by completing binary replacement/removal after the running process exits.
- Render plain output in Windows PowerShell ISE to avoid unreadable ANSI codes and spinner/status glyphs.
- Clean up stale `studioctl` update artifacts from the Windows install directory during uninstall.

## [0.1.0-preview.9] - 2026-05-22

### Added

- Add `studioctl auth login --with-token` for logging in with an existing Studio/Designer API key from standard input.

### Changed

- Update localtest image.

## [0.1.0-preview.8] - 2026-05-13

### Changed

- Breaking: make `--follow` default to `false` for log commands.
- Breaking: rename `studioctl servers` to `studioctl server`.
- Breaking: simplify install scripts by removing `--repo`, `--asset`, `--skip-resources`, `STUDIOCTL_REPO`, `STUDIOCTL_ASSET`, and `STUDIOCTL_SKIP_RESOURCES`.
- Rename `app-manager` to `studioctl-server`, including install/update migration cleanup of legacy runtime files, installed payload, and logs.
- Show progress while `app run --mode container` pulls/builds and starts the app container.
- `studioctl self uninstall` now asks for confirmation; use `-y` or `--yes` for non-interactive uninstall.
- `studioctl auth` uses login through web browser/auth code and Ansattporten session to create Studio API key.

### Fixed

- Redirect unauthenticated app URLs opened from `studioctl app run` through the localtest login page.
- Keep running apps visible in localtest after restarting the localtest environment.
- Improve localtest resource reconciliation so `env up` removes managed resources that are no longer requested, such as pgAdmin or monitoring, without restarting unchanged core containers.

## [0.1.0-preview.7] - 2026-04-29

### Added

- Add `env reset` for localtest to delete persisted localtest and workflow-engine database data, with interactive confirmation.
- Add `env hosts add`, `env hosts remove`, and `env hosts status` for localtest, including managed hosts-file blocks, backup creation, and `--json` output.

### Changed

- Make `--random-host-port` default to `true` for `run` and `app run`.
- Stop running apps, localtest, and app-manager before `self update`, `self uninstall`, and installer replacement.
- Make `self uninstall` remove studioctl home data and env runtime resources.

### Fixed

- Fix install and update flows when no interactive terminal prompt is available.
- Fix workflow-engine database persistence cross-platform support by using a named/managed volume instead of host bind mount.
- Fix app-manager shutdown waits incorrectly reporting that an exited process is still running on Linux systems.
- Reading password input when using `studioctl auth` now works on macOS with bracketed paste enabled.

### Removed

- Breaking: remove `--checks` from `studioctl doctor`; `studioctl doctor` now always runs localtest environment diagnostics and reports localtest, PDF, and workflow-engine health in text and JSON output.

## [0.1.0-preview.6] - 2026-04-20

### Added

- Add `--json` output for `app build`.
- Add `--json` output for `env up`, `env down`, `env status`, and `env logs`.
- Add `--json` output for `servers up`, `servers status`, and `servers down`.
- Add `--json` output for detached `run` and `app run`.
- Add `app ps` for listing running app processes and containers.
- Add `app stop` and top-level `stop` for stopping discovered app processes and containers.
- Add `app logs` for reading app process and container logs.
- Support for multiple instances of the same app and roundrobin loadbalancing similar to deployed environments.

### Changed

- Rename app run mode `native` to `process`.

## [0.1.0-preview.5] - 2026-04-16

### Added

- Windows support, including Podman Desktop
- Support for running apps as containers with `studioctl run --mode container`

### Changed

- Improve networking reliability across runtime configurations
- `studioctl run` now waits for the app to be ready before returning

## [0.1.0-preview.4] - 2026-03-12

### Added

- Colima support

### Changed

- Update localtest images
- Improve `env` output and progress visibility

### Fixed

- Improve `doctor` and `env localtest` container toolchain detection

## [0.1.0-preview.3] - 2026-02-27

### Fixed

- Update to latest PDF container image, to resolve connectivity issues (#17988)

## [0.1.0-preview.2] - 2026-02-27

### Added

- Support `self update` and `self uninstall` for Linux, macOS

### Fixed

- PDF connectivity when running `env localtest` (#17959)
- Handle partial "up" state in `env up` (#17959)

## [0.1.0-preview.1] - 2026-02-25

### Added

- Initial implementation of studioctl CLI tool (#17841)
