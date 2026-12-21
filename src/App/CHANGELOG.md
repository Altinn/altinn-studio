# Changelog

This changelog covers the Altinn app backend packages and the app frontend.
Folders in `src/App` with their own `CHANGELOG.md` are released separately.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Section ordering: Added, Changed, Fixed, Removed, Security, Deprecated.

## [Unreleased]

### Changed

- Breaking: The app libraries use OpenTelemetry 1.22 and no longer include the OpenTelemetry instrumentation packages for ASP.NET Core, HttpClient and the runtime, whose telemetry .NET now emits itself. An app that calls them, such as `AddAspNetCoreInstrumentation`, references the package or removes the call. ([#22715](https://github.com/Altinn/altinn-studio/pull/22715))
- Breaking: HTTP requests the app sends carry the baggage of `Activity.Current` instead of OpenTelemetry's `Baggage.Current`. An app that passes baggage on to the services it calls sets it with `Activity.AddBaggage`. ([#22715](https://github.com/Altinn/altinn-studio/pull/22715))
- Request spans no longer carry exception events. A failed request still has `error.type`, and its exception is logged at ERROR. ([#22715](https://github.com/Altinn/altinn-studio/pull/22715))
- Breaking: The app libraries use Swashbuckle 11 and `Microsoft.OpenApi` 3: ([#22694](https://github.com/Altinn/altinn-studio/pull/22694))
  - remove the app's own `Swashbuckle.AspNetCore` reference, which `studioctl app upgrade v9` does
  - replace `using Microsoft.OpenApi.Models` and the other `Microsoft.OpenApi.*` namespaces with `Microsoft.OpenApi`
  - update Swagger filters, such as an `IOperationFilter`, to the version 3 API
- Fiks IO uses KS.Fiks.IO.Client 8: ([#22694](https://github.com/Altinn/altinn-studio/pull/22694))
  - a reply from the archive that the app cannot handle yet, such as while signing is unavailable, is retried a limited number of times and then reported to the sender as an error
  - at startup, the app logs an error if the account's private key does not match its public key in the Fiks catalog
- Breaking: The v9 app libraries name spans by area and operation, such as `process.get_next_elements`. Update queries, dashboards and alerts to match the new names and keep the old names for v8 apps. ([Span name mapping](https://github.com/Altinn/altinn-studio/pull/22686), [#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Users who can read `ref-data-as-pdf` now preview `pdf` and `subformPdf` tasks with the service owner's rights. Other previews use the user's rights, and `authContext` still reflects the current task. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-viser-det-tjenesteeieren-kan-se), [#22259](https://github.com/Altinn/altinn-studio/issues/22259))
- Breaking: Pass `IAppMetadata` and `IDataElementAccessChecker` when constructing or extending `PdfController`. ([#22259](https://github.com/Altinn/altinn-studio/issues/22259))

### Fixed

- Rendering a PDF no longer saves what `ProcessDataRead` changed in a subform entry. ([#22259](https://github.com/Altinn/altinn-studio/issues/22259))
- For data types with `actionRequiredToRead`, calculations run again on new data at task start. Task completion removes hidden data, shadow fields and `AltinnRowId` and creates the `saveToDataType` copy. ([#22257](https://github.com/Altinn/altinn-studio/issues/22257))

### Removed

- Breaking: Replace `IAppMetadata` methods such as `GetApplicationMetadata()` with `ApplicationMetadata`, `XacmlPolicy` and `ProcessDefinition`. `studioctl app upgrade v9` rewrites awaited calls and direct `.Result` reads, leaving other calls for you to replace. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: Update `IDataClient` form data calls ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
  - use `GetFormData(instance, dataElement)` in place of overloads taking `org` and `app`
  - omit the explicit `Type` and use `InsertFormData(instance, dataTypeId, model)`
  - replace `UpdateData<T>` with `UpdateFormData(instance, model, dataElement)`
- Breaking: Drop `org` and `app` from these `IDataClient` calls ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
  - keep the IDs for `GetBinaryData`, `GetDataBytes`, `GetBinaryDataList` and `DeleteData`
  - pass the instance ID, data type, content type, filename and stream to `InsertBinaryData`
- Breaking: Remove the `user` argument when constructing `UserActionAuthorizerContext` and read `Authentication` instead of `User`. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: Replace `UserActionResult.AddUpdatedDataModel` with `await context.DataMutator.ReplaceFormData(dataElementIdentifier, model)`. The mutator automatically tracks edits to models you read through it. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: Replace `UserHelper` with `IAuthenticationContext`. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: In `ValidationIssue` and `ValidationIssueWithSource`, replace the `CustomTextParams` list with `CustomTextParameters`. Supply a `Dictionary<string, string>` keyed by text resource variable names. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: Stop setting `ValidationIssue.Source`. The validation service supplies it. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))

## [9.0.0-preview.19] - 2026-12-18

### Added

- `deployment/app.yaml` supports per-environment settings ([#22654](https://github.com/Altinn/altinn-studio/pull/22654))
  - `identity` selects the workload identity
  - `routes` adds paths on the owner's host outside `/<org>/` and reserved runtime paths
  - `health` and `shutdown` control probe and shutdown timing
  - `scaling.vertical.fixed` sets guaranteed CPU and memory per replica
- For rare operations where every trace matters, call `activity.SetAlwaysSample()` on a span to keep the entire trace. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Apps can read settings for platform-provisioned services through app configuration. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))

### Changed

- Breaking: Move deployment settings from `deployment/values*.yaml` to `deployment/app.yaml` with `studioctl app upgrade v9`. New apps use runtime defaults without a deployment file. ([#22654](https://github.com/Altinn/altinn-studio/pull/22654))
- Breaking: Apps now export telemetry only over OpenTelemetry (OTLP), and runtime collectors still send it to Application Insights. Outside the runtime or studioctl, set `OTEL_EXPORTER_OTLP_ENDPOINT` to your collector's address. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Update queries and alerts for renamed span, log and resource attributes such as `altinn.instance.guid`, `altinn.process.task.id` and `enduser.id`. The `Telemetry.Labels` constants already use the new values. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: The runtime's collectors now sample traces. Remove `OTEL_TRACES_SAMPLER` and any custom sampler in `RegisterCustomAppServices`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Query the `Altinn.App` meter for metrics such as `altinn.app_lib.instances.created` and use `error.type` for failures. Keep the old metric names and `result` for v8 apps. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Read the app version from `service.version` in telemetry. Remove `AppSettings:AppVersion` and references to the versions on `Telemetry.ActivitySource` and `Telemetry.Meter`, and pass only `AppIdentifier` to the `Telemetry` constructor. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Runtime settings for platform addresses and secrets override `appsettings.json` and environment variables. Remove configuration providers added after runtime settings to avoid startup failure. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Apps load `appsettings.Local.json` only in `Development`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Reading a missing secret through `IConfiguration` returns `null` where `ISecretsClient` threw an exception. Handle missing values explicitly. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Health checks are available at four endpoints ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
  - `/health/startup` reports whether the app has started
  - `/health/ready` includes checks tagged `ready`
  - `/health/live` includes checks tagged `live`
  - `/health` runs every check the app adds, tagged or untagged
- Deployed apps need a Maskinporten client with a usable private key and callback codes of at least 32 bytes to pass readiness checks. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- `http.server.request.duration` excludes health probes and no longer includes the token's client ID. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Collectors receive ASP.NET Core logs at `Warning` or higher. The console still shows lower levels. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- In Application Insights, v9 apps ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
  - omit logs below `Warning` by default
  - show only sampled requests, so use metrics for totals
  - include a leading slash in request paths, as in `POST /{org}/{app}/instances`

### Fixed

- `altinn.app_lib.processes.ended` and `altinn.app_lib.processes.duration` now record every process end. `altinn.app_lib.processes.started` excludes failed instantiations. ([#20672](https://github.com/Altinn/altinn-studio/issues/20672))
- `altinn.app_lib.data.patched` counts form data patches again and records `error.type` for failures. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Searching traces by `altinn.instance.guid` now finds requests for that instance. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))

### Removed

- Breaking: Remove `SimpleTableEnabled` and replace `AddToList` and model-backed `SimpleTable` components with `RepeatingGroup`. For `SimpleTable` rows from external sources, use `List` with `secure: true` and an `IInstanceDataListProvider`. ([#22046](https://github.com/Altinn/altinn-studio/issues/22046))
- Breaking: Replace the Application Insights SDK with `ILogger`, `ActivitySource` or `Meter` and port processors to OpenTelemetry. `studioctl app upgrade v9` removes `ApplicationInsights`, `UseOpenTelemetry` and `UseOpenTelemetryCollector` settings and flags code using `IdentityTelemetryFilter` or `HealthTelemetryFilter`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Apps now read configuration from the runtime in place of the JSON files in `RUNTIME_APP_SECRETS_DIR`. `studioctl app upgrade v9` removes calls to `LoadAppConfig()`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Replace `ISecretsClient` and `AddAzureKeyVaultAsConfigProvider()` with configuration reads such as `configuration["Section:Key"]` for `Section--Key`. `studioctl app upgrade v9` rewrites supported calls and lists the rest. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Breaking: Local runs no longer read `App/secrets.json`. Move development secrets to .NET user secrets or `appsettings.Local.json`. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Breaking: The platform proxy now supplies the subscription key and platform access token ([#21765](https://github.com/Altinn/altinn-studio/issues/21765))
  - remove `PlatformSettings.SubscriptionKey`, `IAccessTokenGenerator`, `platformAccessToken` arguments and the `PlatformAccessToken` header
  - `studioctl app upgrade v9` removes obsolete settings and recognized subscription key header assignments, then reports remaining uses
- Breaking: Remove `JWTCookieAuthentication` and `AddJwtCookie` registrations. Replace `JwtTokenUtil` with `IAuthenticationContext.Current` for the caller and `Current.Token` for the token. ([#22656](https://github.com/Altinn/altinn-studio/pull/22656))
- Breaking: Remove registrations for `Altinn.App.Api.Infrastructure.Health.HealthCheck` and references to `default_health_check`. Use `/health` without the default check. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))

### Security

- Request authentication ([#22656](https://github.com/Altinn/altinn-studio/pull/22656))
  - the bearer token takes precedence over the runtime cookie for authentication, `IAuthenticationContext.Current` and platform calls
  - apps accept runtime cookies split into chunks
  - apps ignore the unused `.ALTINNTOKEN` cookie
- App libraries no longer log national identity numbers, usernames, email addresses, party URN values, signees or signing documents directly. Failed lookups log status codes and can include user IDs or party UUIDs. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- App libraries no longer log platform request and response bodies or Fiks Arkiv records directly. Logged exception messages can still contain response bodies. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))

## [9.0.0-preview.18] - 2026-12-16

### Added

- Build warnings flag PDFs that may differ when generated as the service owner ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-viser-det-tjenesteeieren-kan-se), [#22259](https://github.com/Altinn/altinn-studio/issues/22259))
  - `ALTINNAPP0802` flags mismatched read permissions
  - `ALTINNAPP0803` flags `authContext` expressions
  - `ALTINNAPP0804` flags `ProcessDataRead` and options providers requiring a signed-in user
- Build warning `ALTINNAPP0807` flags reads of `HttpContext.User` or the `Authorization` header outside controllers, filters, middleware and top-level statements in `Program.cs`. Use `IAuthenticationContext.Current` instead. ([ALTINNAPP0807](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0807/), [#22435](https://github.com/Altinn/altinn-studio/issues/22435))
- Build warning `ALTINNAPP1100` flags validation issues with `RowIndexes` but no `ComponentId`, or with `Field` but no `DataElementId` where the validator cannot supply it automatically. ([ALTINNAPP1100](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1100/), [#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Set `AppSettings.CacheFormDataInWorkflowState` to include data models in workflow state. The dashboard shows model changes when caching is on and encryption is off, as in development by default. ([#22189](https://github.com/Altinn/altinn-studio/pull/22189))
- `AppSettings.EncryptWorkflowEngineData` encrypts workflow state, command payloads and mailbox messages by default outside development, including in TT02. The request context remains readable. ([#22187](https://github.com/Altinn/altinn-studio/issues/22187))
- Set `requiredIndicatorStyle` to `asterisk` in `App/ui/Settings.json` or under `pages` in a task or subform's `Settings.json`. Required fields show an asterisk and a banner explains its meaning. ([#22356](https://github.com/Altinn/altinn-studio/issues/22356))
- With `RemoveHiddenData` off, enable `AppSettings.ValidateWithoutHiddenData` to validate the data model and XSD without hidden values while keeping the stored data. Check for newly missing required values. ([Altinn/app-lib-dotnet#1913](https://github.com/Altinn/app-lib-dotnet/issues/1913))
- Multiple `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, `IOnTaskAbandoningHandler` or `IOnProcessEndedHandler` implementations now run in registration order. Register each type only once per hook or the app will fail to start. ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))
- Handlers in one hook step ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))
  - share a `StepId`, so use distinct idempotency keys for calls to the same receiver
  - use the first specified `StepOptions`
  - stop on failure and all run again on retry

### Changed

- Breaking: To let users go back before paying, list `reject` in the payment task's BPMN actions. Otherwise Back returns `409` until payment is complete. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- Breaking: Give successive payment tasks separate `paymentDataType` values. Each payment must belong to the current task. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- Breaking: Older previews cannot read encrypted workflow state. Even if you set `EncryptWorkflowEngineData` to `false` for the first deployment, finish active workflows before upgrading. ([#22187](https://github.com/Altinn/altinn-studio/issues/22187))
- Breaking: `ALTINNAPP1016` is now a build error. Remove legacy `allowedContributers` and set `allowedContributors` to `["app:owned"]` for payment and signee state data types and the signature data type of every task with `signatureConfig`. ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
- Breaking: `ALTINNAPP1032` requires `actionRequiredToRead` and `actionRequiredToWrite` for signatures in any `signatureConfig` and signee states on signing tasks ([#22200](https://github.com/Altinn/altinn-studio/pull/22200), [#22207](https://github.com/Altinn/altinn-studio/pull/22207))
  - reserve writes for the service owner. User read access is optional
  - `studioctl app upgrade v9` (`0.1.0-preview.37`+) fills missing actions and sets app ownership
- Breaking: `ALTINNAPP1031` requires signatures ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
  - use a positive `minCount` on a signature data type unused by earlier tasks
  - include the signing task in `taskIds` or enable `runDefaultValidator`
  - `studioctl app upgrade v9` fixes or flags missing counts
  - suppress only with equivalent validation
- Breaking: Build error `ALTINNAPP1033` flags shadow fields on form data signed by the task it belongs to. Move temporary values to an unsigned model and remove `appLogic.shadowFields` from the signed one. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- Breaking: In workflow callbacks, replace HTTP user lookups with `IAuthenticationContext.Current` and handle `Authenticated.App` to fix build errors `ALTINNAPP0805` and `ALTINNAPP0806`. `studioctl app upgrade v9` rewrites common user ID lookups. ([ALTINNAPP0805](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0805/), [ALTINNAPP0806](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0806/), [#22435](https://github.com/Altinn/altinn-studio/issues/22435))
- Breaking: When a task signs its own form data, replace the `SigningActions` sign button with an `ActionButton` using `sign`. Calling `sign` through `POST .../actions` returns `409` with `SignBySubmitting`. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- Breaking: `GetCleanAccessor()` and validators using `ShouldRunAfterRemovingHiddenData` omit hidden repeating group rows and unchecked `Checkboxes` rows with a `checked` binding. Use `ToOriginalField` to find the original field after row indexes shift. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: Expression validation and validators using `ShouldRunAfterRemovingHiddenData` now check values kept by `removeWhenHidden: false`. Make those values valid or remove the setting to prevent blocked submissions. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22555](https://github.com/Altinn/altinn-studio/pull/22555))
- Validation issues from `ShouldRunAfterRemovingHiddenData` validators now point to visible rows. If the component is unknown, the index count differs from the group depth or rows cannot be mapped, the app clears `ComponentId` and `RowIndexes` but keeps `Field`. ([#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: Update `IInstanceDataAccessor` implementations ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22502](https://github.com/Altinn/altinn-studio/issues/22502))
  - return `ICleanInstanceDataAccessor` from `GetCleanAccessor()`
  - implement `TranslateTextKey` to translate text using variables from the accessor's data
- If a validation issue has a `customTextKey` but no `description`, its description now uses values from the correct data element and row. ([#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: Validation returns `500` if an issue has `RowIndexes` without `ComponentId`, a `DataElementId` outside the instance, or a `Field` that still lacks `DataElementId` after automatic assignment. Fix these issues in your validators. ([ALTINNAPP1100](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1100/), [#22266](https://github.com/Altinn/altinn-studio/pull/22266), [#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Breaking: `IValidationService.ValidateInstanceAtTask` and `ValidateIncrementalFormData` now use the data accessor's `Language`. `studioctl app upgrade v9` removes the `language` argument. ([#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Breaking: For `TooFewDataElementsOfType` and `TooManyDataElementsOfType` issues, read the data type from `customTextParameters.dataType` instead of `field`. ([#22266](https://github.com/Altinn/altinn-studio/pull/22266))
- Breaking: Update the workflow engine to support collection event streams or requests can time out. Requests to create an instance, advance the process or resume a failed task now return as soon as the work finishes. ([#21977](https://github.com/Altinn/altinn-studio/pull/21977))
- Build check `ALTINNAPP0002` now flags invalid JSON anywhere in `config/applicationmetadata.json`, including leading zeros and trailing text. ([#22392](https://github.com/Altinn/altinn-studio/pull/22392))
- Breaking: Update Storage and localtest before upgrading. Service tasks need support for saving `callerResult` even when data is unchanged, and retried steps must be able to check whether their saves succeeded. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177), [#22336](https://github.com/Altinn/altinn-studio/pull/22336))
- Breaking: Finish active workflows on the previous preview before upgrading. Retrying a step across the upgrade can start the next step twice or fail to resume a saved service task. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177))
- Breaking: Service task steps now require the service owner's identity to save their result, even if a custom token has write permission. Remove conflicting `OverrideAuthenticationMethod` calls. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177))
- Process hook errors now name the handler that failed, except for errors reading missing or changed data elements. ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))

### Fixed

- Early payment confirmation now returns `409` with `PaymentNotCompleted` and leaves the form usable. Before retrying, check `GET /payment` if you have read access or run full validation for `PaymentNotCompleted`. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- Each instance creation step retries for up to 30 seconds, except an initial service task. If creation fails before the instance is ready, the app attempts deletion with the caller's `delete` permission and returns `recommendedAction: retryInstanceCreation` after deletion. ([#22145](https://github.com/Altinn/altinn-studio/issues/22145))
- Notification orders
  - `SendingTimePolicy.Daytime` limits SMS to daytime at instantiation and through `INotificationOrderClient`. Use `Anytime` or `allowSendingAfterWorkHours: true` for overnight delivery ([#22522](https://github.com/Altinn/altinn-studio/issues/22522))
  - `INotificationOrderClient` accepts `RequestedSendTime` set to `DateTime.UtcNow` or omitted, subject to the sending policy ([#22527](https://github.com/Altinn/altinn-studio/issues/22527))
- Removing hidden data at task end no longer deletes the wrong repeating group rows in groups with more than ten rows on systems without ICU. ([#22505](https://github.com/Altinn/altinn-studio/pull/22505))
- Deleting a data model no longer clears the data values and presentation texts derived from it. ([#22189](https://github.com/Altinn/altinn-studio/pull/22189))
- XSD validation now checks the data as it will be stored after hidden data removal. Required elements, default values such as `0` and fields kept by `removeWhenHidden: false` can still cause errors. ([Altinn/app-lib-dotnet#1913](https://github.com/Altinn/app-lib-dotnet/issues/1913))
- After a rejected submission, validators with `NoIncrementalValidation` no longer run on every save. Their messages explain that the errors remain until the next submission. ([#21338](https://github.com/Altinn/altinn-studio/issues/21338))
- Checkboxes that create rows in a repeating group stay checked while another field in a row has a value the data model cannot store, such as a half-typed number. ([Altinn/app-frontend-react#4428](https://github.com/Altinn/app-frontend-react/issues/4428))
- Comments in `config/applicationmetadata.json` or a UI folder's `Settings.json` no longer trigger `ALTINNAPP0002` or prevent other build checks. ([#22392](https://github.com/Altinn/altinn-studio/pull/22392))
- Workflow callbacks, notification condition checks and Nets payment webhooks no longer fail immediately after callback code rotation in apps with multiple replicas. ([#21872](https://github.com/Altinn/altinn-studio/issues/21872))
- Local service tasks, hooks and PDFs use the app owner's organization number from the CDN, falling back to Digdir's number for `ttd`, unknown owners or failed lookups. Update localtest to use this change. ([#22366](https://github.com/Altinn/altinn-studio/pull/22366))
- Signing no longer fails in a task with `uniqueFromSignaturesInDataTypes` when a signature data type it names has `actionRequiredToRead`. ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
- Archived form data now matches its signature when a task signs its own data. Signing clears row IDs and applies the configured hidden data removal before creating the signature, even if validation then prevents submission. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- After a lost response, retries skip the handler if the workflow engine flags an unsettled attempt and Storage confirms a matching save. The engine prevents duplicate next steps while it retains the step ID. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177), [#22336](https://github.com/Altinn/altinn-studio/pull/22336))
- Workflow retries no longer lose a saved result when another attempt replaces or deletes a file or model. Without a matching save, missing content triggers a retry and a version mismatch fails permanently. ([#22339](https://github.com/Altinn/altinn-studio/pull/22339))
- During a rolling deployment, replicas running preview.18 or later defer incompatible workflow steps for up to a day by default. Older replicas can still reject unknown commands. ([#21866](https://github.com/Altinn/altinn-studio/issues/21866))
- With cached form data, a workflow no longer reports a failed event registration or instantiation notification just because the instance has changed or been deleted. ([#22553](https://github.com/Altinn/altinn-studio/pull/22553))

### Removed

- Breaking: Update these uses of `Altinn.App.Core` ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
  - use `IInstanceDataAccessor.GetFormDataWrapper` to get an `IFormDataWrapper` in place of `DataModelWrapper`
  - use `IFrontendFeatures.GetDictionary()` for `GetFrontendFeatures()`
  - replace `AddAltinn3CodeList` with an options request using `lib**{creatorOrg}**{codeListId}**{version}`
  - remove `MetricsSettings` and `IgnorePropertiesWithPrefix`
- Breaking: Pass an `Expression[]` to the `Expression` constructor in place of a `List<Expression>`. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: Pass an `IInstanceDataMutator` to the `UserActionContext` constructor in place of an `Instance`. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: The app libraries removed `IAppEvents` and `DefaultAppEvents`. Move `OnEndAppEvent` logic, which v9 never called, to `IOnProcessEndedHandler` and put blocking checks in validation or the last task's ending or abandoning hook. ([#21877](https://github.com/Altinn/altinn-studio/pull/21877))
- Breaking: Replace `IEmailNotificationClient`, `ISmsNotificationClient` and their models with `INotificationOrderClient`. `studioctl app upgrade v9` rewrites most uses and flags the rest. ([notifications documentation](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/notifications/), [Altinn/altinn-notifications#1483](https://github.com/Altinn/altinn-notifications/issues/1483))
- Breaking: Hidden rows are always deleted from clean data. `studioctl app upgrade v9` removes `RowRemovalOption` from calls such as `LayoutEvaluator.RemoveHiddenData` and `GetCleanAccessor`. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458))

## [9.0.0-preview.17] - 2026-12-03

### Added

- Repeating group rows show an icon for the most severe validation message. Select it to see messages linked to their fields, or edit the row in the table to see the messages below it. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853), [#19946](https://github.com/Altinn/altinn-studio/issues/19946))
- In a process hook or service task, `Authenticated.App.OnBehalfOf` identifies the user, system user or service owner who started the work. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))

### Changed

- Repeating group rows with errors keep their configured edit-button text. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853))
- Errors on a repeating group row's data object now appear on the row and in the error summary. Resolve them before saving the row or choosing **Next**. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853))
- Breaking: Startup fails if a custom `IServiceTask` uses any built-in task type or a custom `IProcessTask` uses a built-in service task type. Give the task a unique type and update `process.bpmn`. ([#20919](https://github.com/Altinn/altinn-studio/issues/20919))
- Breaking: Workflows queued by earlier v9 previews fail at their next callback, even after you resume them. Finish those workflows on the previous app version before upgrading. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- Breaking: Update localtest before running the app locally. Older workflow engines reject workflows started by this version. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- Breaking: An organization's Maskinporten token alone cannot create instances or advance the process. Use a system user if the token lacks the service owner scope. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))

### Fixed

- The task error report now shows field errors missing both `dataElementId` and `componentId`, so users can see why submission failed. ([#22250](https://github.com/Altinn/altinn-studio/pull/22250))
- If Storage cannot supply a specific file version, the workflow step can read the current file when it still matches the captured version. A changed file still causes a conflict. ([#22233](https://github.com/Altinn/altinn-studio/pull/22233))
- `UserProfile` prefill fills its fields again when a task starts, and when a process hook calls `IPrefill.PrefillDataModel`. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- The receipt page now shows a receipt without attachments when every data type has `autoDeleteOnProcessEnd`. ([#21999](https://github.com/Altinn/altinn-studio/pull/21999))

### Security

- Breaking: `process/next` now requires permission to complete the task, such as `write` or `sign`, even when callers specify `read` or a custom action. A configured `reject` action still requires only `reject`. ([#22220](https://github.com/Altinn/altinn-studio/pull/22220))

## [9.0.0-preview.16] - 2026-11-30

### Added

- Build check `ALTINNAPP0704` flags unused methods named after an `IProcessTask` member they do not implement, including methods with the wrong signature. ([ALTINNAPP0704](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0704/), [#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- You can set `StageContext.ExecutionReferenceTime` when constructing a context in tests. ([#22150](https://github.com/Altinn/altinn-studio/issues/22150))
- `GET .../pdf/preview?dataElementId=` previews a subform without `taskId` when exactly one PDF task renders its data type. If several match, supply `taskId` to avoid a `400` response. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))

### Changed

- Breaking: Finish active service tasks on the previous preview before upgrading. Otherwise, later stages, including the final stage, can run twice. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Breaking: In `IServiceTask.DefineExecute`, compose `Stage` and `ExternalStage` calls on `PipelineBuilder.ServiceTask` and return `void`. Rerun `studioctl app upgrade v9` to migrate preview code. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#egendefinerte-systemoppgaver-trenger-ny-form-og-nye-svarverdier), [#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Use `ServiceTaskResult.EndTask(action)` to finish a task early. Otherwise the task ends after its last stage, so remove `Finally` and `ServiceTaskResult.Success`. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Create results through `ServiceTaskResult`, `ServiceTaskReplyResult` or `StageResult` factories ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
  - store results as those base types
  - replace `SuccessfulServiceTaskResult` checks with `CompletedServiceTaskResult` or `EndedServiceTaskResult`
  - pattern-match failures to access the read-only `Kind` and `ErrorMessage` properties
- Breaking: Replace custom `HandlerResult` subclasses and `SuccessfulHandlerResult` or `FailedHandlerResult` constructors with `HandlerResult.Success()`, `FailedRetryable` or `FailedPermanent`. Store results as `HandlerResult` and match `FailedHandlerResult` to access the read-only `Kind` and `ErrorMessage` properties. ([#22131](https://github.com/Altinn/altinn-studio/pull/22131))
- Breaking: Replace mailbox handles, `HandleReplies` and `ConcludeOnReplies` with `ExternalStage(send, onReply, timeout, onTimeout)`. Send with a `ReplyAddress` and return `ServiceTaskReplyResult` from reply handlers. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Set `ExternalStage` timeouts to 21 days or less. Longer timeouts prevent the app from starting. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- `ExternalStage` waits seven days by default and fails on timeout unless you supply `onTimeout`. A failed step leaves the reply address open. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Change `DefineStart`, `DefineEnd` and `DefineAbandon` to take `PipelineBuilder.Lifecycle` and return `void`. Remove `Build()` calls. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Update `IServiceTaskReplyForwarder.ForwardReply` calls to use `replyAddressId`. Replace `ServiceTaskReplyForwardException.MailboxId` with `ReplyAddressId` and `ServiceTaskReplyForwardOutcome.MailboxFull` with `TooManyReplies`. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Studio's admin panel and the workflow engine list stages after the first as “Service task stage”. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Fiks Arkiv tasks now fail after one day without a receipt. Fiks IO also keeps the outgoing message for one day. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))

### Fixed

- The OpenAPI description now lists `ProcessAction` and `ServerAction` as the `type` values for `userActions`. Regenerate clients that expect numbers. ([#22168](https://github.com/Altinn/altinn-studio/pull/22168))
- Attachments in repeating groups ([#22139](https://github.com/Altinn/altinn-studio/pull/22139))
  - disappear with the deleted row, including attachments in nested rows
  - can be deleted while the form is saving
- Apps running against LocalTest no longer log `Not able to generate access token` on every call to Register, Profile and other platform services. ([#22165](https://github.com/Altinn/altinn-studio/pull/22165))
- Forms with large repeating groups now generate PDFs faster. ([#22148](https://github.com/Altinn/altinn-studio/pull/22148))
- When Storage can still supply the original file version, a process transition no longer gets stuck in `processing` if a step that replaced or deleted the file runs again. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))
- Adding a stage during deployment no longer stalls a running service task. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Retried eFormidling shipments no longer omit attachments that failed to upload on the first attempt. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))
- When Storage returns `403` while saving a process step, the app now logs which service owner permissions to check in `config/authorization/policy.xml`. The callback still retries because the failure can be temporary. ([#21739](https://github.com/Altinn/altinn-studio/pull/21739))

### Removed

- The build no longer checks mailbox handles with `ALTINNAPP0702` and `ALTINNAPP0703`. Use `ExternalStage` to define the send and reply handlers together. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))

## [9.0.0-preview.15] - 2026-11-25

### Added

- Data processors, process hooks and service tasks can replace a form's data model with `await dataMutator.ReplaceFormData(element, model)`. Later reads and changes use the replacement. ([#22029](https://github.com/Altinn/altinn-studio/pull/22029))
- Set `PlatformFrontendSettings:Development` to `true` in test environments to enable developer tools, layout checks and error details. TT02 and localtest enable them by default. ([#21860](https://github.com/Altinn/altinn-studio/pull/21860))
- To confirm instances as complete when the process ends, set `"onProcessEnd": { "confirm": true }` in `applicationmetadata.json`. Grant the app owner `complete` in the policy. ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- In `Development` and `Staging`, add `?frontendVersion=9.0.0-preview.10` to the app URL to try a published frontend, or choose “Frontend versjon” where developer tools are enabled. Production ignores the override. ([#21397](https://github.com/Altinn/altinn-studio/issues/21397))

### Changed

- Breaking: eFormidling and Fiks Arkiv no longer confirm instances as complete ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718), [#21944](https://github.com/Altinn/altinn-studio/pull/21944))
  - `studioctl app upgrade v9` removes `successHandling.markInstanceComplete` and enables `onProcessEnd.confirm` when it detects v8 confirmation
  - it preserves an existing `onProcessEnd.confirm: false`. Check warnings for unresolved settings
- Breaking: `onProcessEnd.confirm` applies to every environment. Check upgrade warnings if environments used different `markInstanceComplete` values, as enabling confirmation in one can now enable it everywhere. ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718), [#21944](https://github.com/Altinn/altinn-studio/pull/21944))
- Rejected Maskinporten credentials in Fiks Arkiv apps now fail the first request that needs a token, allowing the app to start. ([#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- Forms and data processors can change locked data in tasks listed in `taskIds`. Locked data without `taskIds` remains read-only. ([#22099](https://github.com/Altinn/altinn-studio/pull/22099))
- Breaking: Task boundaries no longer lock or unlock data, so data locked before the upgrade stays locked. To check whether data can change, compare the current task with `taskIds` instead of reading `DataElement.Locked`. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- Breaking: Finish transitions with pending `LockTaskData` or `UnlockTaskData` steps before upgrading. If a transition fails at either step, resume it on the previous version. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- Before rolling back to v8, enable `AppSettings:EnforceDataTypeTaskId` to prevent later tasks from changing data left unlocked by v9. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- List stacks columns on phones and tablets, including in read-only views and Summary2, and supports sorting only in desktop view. Choose which columns appear with `tableHeadersMobile`. ([#22000](https://github.com/Altinn/altinn-studio/pull/22000))

### Fixed

- `process/next` and `process/resume` now rerun a failed service task left by v8, so the process no longer skips work such as sending a shipment. The task's start hooks run a second time. ([v9 upgrade guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/upgrade/), [#20991](https://github.com/Altinn/altinn-studio/issues/20991))
- Transitions now retry when a callback reaches a v8 replica during a rolling deployment. After a rollback, redeploy v9 before the step's retry budget expires (one day by default). ([#21866](https://github.com/Altinn/altinn-studio/issues/21866))
- eFormidling shipments no longer include data elements marked for deletion. ([#22060](https://github.com/Altinn/altinn-studio/pull/22060))
- Retries of the same workflow request no longer conflict when only the signed state or labels change. A different step payload or collection key still causes a conflict. ([#21609](https://github.com/Altinn/altinn-studio/pull/21609))
- `Datepicker` fields bound to `DateTime` now show a validation message for invalid or unfinished dates instead of crashing the form. ([Altinn/app-frontend-react#4180](https://github.com/Altinn/app-frontend-react/issues/4180))

### Removed

- Breaking: `IProcessTaskDataLocker` is removed. Use the data type's `taskIds` to control which tasks can change its data. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))

## [9.0.0-preview.14] - 2026-11-20

### Changed

- Breaking: “Back to summary” and “Back to page” now follow “Next” validation by default. Set `validateOnBackToSummary` to `{ "page": "current", "show": [] }` to skip return validation. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#returknapper-følger-valideringen-for-neste), [Altinn/app-frontend-react#1862](https://github.com/Altinn/app-frontend-react/issues/1862))
- Breaking: Clearing a non-nullable number or Boolean now restores its initializer or defaults to `0` or `false`. Check initializers for fields cleared by hidden data removal or `IFormDataWrapper.Set`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Calculations merge rows by `altinnRowId` when given unique, nonempty GUIDs on every row. Omit all IDs to merge by position, as duplicate or partial IDs prevent the update. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Form and server expressions now accept spaces around numbers. Errors now explain that decimal commas remain invalid. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Breaking: Server expressions now reject Boolean strings such as `TRUE` and `True`. Use `true`, `false`, `1` or `0`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Calculations skip incompatible results, including Booleans in number fields and lists containing `null` for non-nullable items. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- If a calculation returns `null` for a non-nullable number or Boolean, the form keeps the current value until the server restores the initializer or default on save. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- The form's `dataModel` expression now returns all properties of objects and list rows, with `null` for missing values. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))

### Fixed

- Decimal fields now store calculated fractions such as `0.1 + 0.2` as `0.3` without extra digits. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- A failed server calculation no longer prevents saving or running other calculations. The field keeps its value and the app logs the error. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Forms no longer keep saving and block navigation when a calculation returns `null`, for example after an input is cleared. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Calculations now update a top-level list item such as `numbers[1]` without creating a separate field. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Generated data model wrappers no longer overwrite number or text list items when a path continues past the item, as in `numbers[0].v`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Outside UTC, `Datepicker` now highlights the selected date and uses the correct default date range when `minDate` and `maxDate` are unset. ([#22012](https://github.com/Altinn/altinn-studio/pull/22012))

## [9.0.0-preview.13] - 2026-11-19

### Added

- Breaking: Build error `ALTINNAPP1030` flags exclusive gateways that check `gatewayAction` immediately after `pdf`, `subformPdf` or `eFormidling` tasks. Route on other conditions because these tasks return no action. ([ALTINNAPP1030](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1030/), [#21997](https://github.com/Altinn/altinn-studio/pull/21997))
- Processors, hooks and service tasks can change `Instance.DataValues` and `Instance.PresentationTexts` through `IInstanceDataMutator`. Leave keys derived from `dataFields` or `presentationFields` unchanged to avoid a failed save. ([#22009](https://github.com/Altinn/altinn-studio/pull/22009))
- Calculations can set list and object fields. Objects keep unspecified properties, and list rows match by position and keep their `altinnRowId` unless the result supplies one. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928), [Altinn/app-lib-dotnet#1821](https://github.com/Altinn/app-lib-dotnet/pull/1821))
- Calculations now run when an instance is created, so the instance stores the values users see when they open the form. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))

### Changed

- Breaking: `calculations` in `models/<dataType>.calculation.json` must be an ordered list of `field` and `expression` pairs. Run `studioctl app upgrade v9` to convert the old object format before starting the app. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928), [Altinn/app-lib-dotnet#1821](https://github.com/Altinn/app-lib-dotnet/pull/1821))

### Fixed

- Local apps can call Altinn APIs as the service owner through `UseMaskinportenAltinnAuthorization` or `IMaskinportenClient.GetAltinnExchangedToken` without a Maskinporten client. ([#21962](https://github.com/Altinn/altinn-studio/pull/21962))

### Removed

- Breaking: Replace `IAppResources.GetCalculationConfiguration` with `GetCalculationConfig`. It returns `null` for a missing file and a configuration object for an empty calculations list. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))

## [9.0.0-preview.12] - 2026-11-17

### Added

- Set `hideOptionalIndicator` to `true` in `Settings.json` to hide “Valgfritt” across the app or for a task. A component's `labelSettings.optionalIndicator` takes precedence. ([#21758](https://github.com/Altinn/altinn-studio/issues/21758))
- Use `tableColumns` to set column widths in List tables. ([#21815](https://github.com/Altinn/altinn-studio/pull/21815))
- System users can use an app whose `policy.xml` requires authentication level 4 when the policy lowers the requirement for system users with the `urn:altinn:minimum-authenticationlevel-systemuser` obligation. ([Altinn/app-lib-dotnet#1855](https://github.com/Altinn/app-lib-dotnet/issues/1855))

### Changed

- Breaking: `ALTINNAPP0502` rejects `async void` methods, local functions and lambdas, except event handlers taking `object` and `EventArgs` or a subclass of `EventArgs`. Return `Task` and await calls to the flagged functions. ([ALTINNAPP0502](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0502/), [#19788](https://github.com/Altinn/altinn-studio/issues/19788))
- Breaking: Explicit validation on NavigationButtons, NavigationBar and CustomButton actions configured in layouts takes precedence. Remove forward rules to inherit defaults, but keep explicit backward rules if you need validation when going back. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#navigasjonskomponenter-bruker-egne-valideringsinnstillinger), [#21845](https://github.com/Altinn/altinn-studio/pull/21845), [#21848](https://github.com/Altinn/altinn-studio/pull/21848))
- Breaking: Inherited `init`-only properties or recursion through a base class can disable generated wrappers for all models. Change the model or, if `TreatWarningsAsErrors` blocks the build, list `CS8785` and `AD0001` in `WarningsNotAsErrors`. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- Breaking: The app libraries now use stable .NET 11. Install .NET SDK 11.0.100 or newer, as new apps no longer accept prerelease SDKs. ([#21863](https://github.com/Altinn/altinn-studio/pull/21863))

### Fixed

- `AttachmentList` links stay clickable after a field changes or a `CustomButton` runs a server action, including links to newly generated files. ([#17706](https://github.com/Altinn/altinn-studio/issues/17706))
- Backend expressions can now read inherited properties on derived data model classes. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- Self-referencing data models and `init`-only properties now produce warnings `CS8785` and `AD0001` in place of compiler crashes or errors in generated code. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- Schema validation now shows a field's custom `errorMessage` even when the schema defines it through a nested `$ref`. ([Altinn/app-frontend-react#4389](https://github.com/Altinn/app-frontend-react/issues/4389))
- Windows users can upload `.7z` files reported as `application/x-compressed` when the data type allows that content type. ([Altinn/app-lib-dotnet#1905](https://github.com/Altinn/app-lib-dotnet/pull/1905))
- Copying an instance with `copyInstanceSettings.includeAttachments` now works for models with indexers or read-only properties. The copy also gets the correct attachment IDs in nested lists. ([Altinn/app-lib-dotnet#1895](https://github.com/Altinn/app-lib-dotnet/pull/1895))
- App JSON files containing comments or trailing commas no longer cause startup, expression evaluation, or resource loading to fail. ([#21846](https://github.com/Altinn/altinn-studio/pull/21846))
- `Settings.json` now honors ([#21825](https://github.com/Altinn/altinn-studio/pull/21825))
  - `navigationTitle`, `hideAppNameInPdf` and `validationOnNavigation` on individual tasks
  - `expandedByDefault: true` even on inactive navigation groups
  - `show: ["Invalid"]` for navigation validation at app and task level
- List tables with many text cells render faster, including read-only tables. ([#21814](https://github.com/Altinn/altinn-studio/pull/21814))
- Forms with many Datepicker components render and respond faster while their calendars are closed. ([#21813](https://github.com/Altinn/altinn-studio/pull/21813))
- When `CommunicationConfig.Notification` omits `MobileNumber` or `EmailAddress`, signing notifications use registered details for that channel. Organizations still receive notifications at explicitly supplied addresses, and service owners pay for SMS sent to registered numbers. ([#21391](https://github.com/Altinn/altinn-studio/pull/21391))
- When a signing task ends, organizations represented by signees now lose that task's delegated read and sign rights and `AdditionalActionsToDelegate`. The fix does not revoke rights from tasks that ended before the upgrade. ([#21399](https://github.com/Altinn/altinn-studio/pull/21399))

## [9.0.0-preview.10] - 2026-11-09

### Added

- Breaking: Supply both `WorkflowId` and `StepId` as `Guid` values when constructing process hook contexts. To keep external calls idempotent across retries, derive each key from `StepId` and a stable call name. ([#21715](https://github.com/Altinn/altinn-studio/pull/21715))

### Changed

- Breaking: The data patch API no longer exposes JsonPatch.Net ([#21762](https://github.com/Altinn/altinn-studio/pull/21762))
  - use `JsonPatchOperation.ParseList` for `DataPatchRequest.Patch` and `PatchListItem.Patch`
  - remove `InternalPatchService` from controller constructors
  - remove references to the internal `DataPatchResult`
- Breaking: Avoid `move`, `copy` and paths starting with `#` in data patches, as they return `400 Bad Request`. Update checks for the `detail` text of a failed `test`. ([#21762](https://github.com/Altinn/altinn-studio/pull/21762))
- Task-start hooks and stages now write in the new task, which Storage already lists as current. If startup fails, resume the instance in the new task. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- Breaking: Let active transitions finish before upgrading. Transitions with a pending `MutateProcessState` step fail when they reach it. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- `process/next` and `process/resume` return `202 Accepted` when a task-start stage defers. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- Apps and PDFs now use Inter. Check that labels and values still fit in narrow columns. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))
- Build check `ALTINNAPP1017` identifies each unknown task in `taskIds`. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Breaking: Use `taskIds` in `applicationmetadata.json` to bind a data type to one or more tasks. `studioctl app upgrade v9` replaces `taskId`, and `ALTINNAPP0603` and `ALTINNAPP0604` report remaining uses. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Breaking: For task-bound data types, include every task that writes data in `taskIds`, including writes from hooks, service tasks and `IDataClient`. After process end, Storage allows only `autoDeleteOnProcessEnd` deletions of task-bound data. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Forms are about 100 pixels wider on screens at least 1200 pixels wide and no longer shrink when the window widens past that threshold. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))

### Fixed

- The loading screen no longer stays visible when the next task opens before the transition finishes. ([#21696](https://github.com/Altinn/altinn-studio/pull/21696))
- Payment pages now ([#21683](https://github.com/Altinn/altinn-studio/pull/21683))
  - show the correct payment and order details after users switch submissions, tasks or languages
  - refresh the status after successful payments without an external redirect
- `/{org}/{app}/v1/customOpenapi.json` no longer returns a server error for data types without a task, such as `ref-data-as-pdf`. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Required read-only fields such as calculated sums no longer show “Må fylles ut”. ([#21565](https://github.com/Altinn/altinn-studio/issues/21565))

### Removed

- Breaking: Replace `GET .../data/{dataGuid}/validate` with `GET .../instances/{instanceOwnerPartyId}/{instanceGuid}/validate`, which validates only the current task. Filter by `dataElementId` for a single element. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#vi-har-fjernet-datadataguidvalidate), [#21783](https://github.com/Altinn/altinn-studio/pull/21783))
- Breaking: Drop `IAppMetadata` from `ValidateController` constructor calls and remove checks for `DataElementValidatedAtWrongTask` and `Altinn.App.Core.Models.Validation.ValidationException`. ([#21783](https://github.com/Altinn/altinn-studio/pull/21783))
- Breaking: Apps always enforce task bindings when `taskIds` is nonempty. List all relevant tasks in `taskIds` and run `studioctl app upgrade v9` to remove `AppSettings.EnforceDataTypeTaskId`. ([#21464](https://github.com/Altinn/altinn-studio/pull/21464))

## [9.0.0-preview.9] - 2026-10-28

### Added

- Studio's admin panel shows pipeline steps by method name, such as “Store receipt” for `StoreReceipt`. Lambdas and the service task's own `Execute` supply no name. ([#21580](https://github.com/Altinn/altinn-studio/pull/21580))
- `workflow.firstFailedAt` shows when the current step's run of consecutive failures began. ([#21380](https://github.com/Altinn/altinn-studio/issues/21380))
- Preview PDF and subform PDF tasks in the developer tools before reaching them. `GET .../pdf/preview`, now listed in OpenAPI, accepts `taskId` and `language`, and requires `dataElementId` for subform PDFs. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Build checks compare data types in `process.bpmn` with `applicationmetadata.json` ([#21024](https://github.com/Altinn/altinn-studio/pull/21024))
  - `ALTINNAPP1013`–`ALTINNAPP1015` block builds for missing or incompatible types
  - `ALTINNAPP1016`–`ALTINNAPP1019` warn about ownership, unknown tasks and ignored IDs
- New `process.bpmn` checks flag configuration problems ([#21025](https://github.com/Altinn/altinn-studio/pull/21025))
  - `ALTINNAPP1020` blocks builds for missing or invalid required settings
  - `ALTINNAPP1021` and `ALTINNAPP1022` warn about misspelled elements and unsupported `env` attributes
- Build errors for `subformPdf` tasks identify invalid `subformUiFolder` values (`ALTINNAPP1024`) and obsolete `subformComponentId` or `subformDataTypeId` settings (`ALTINNAPP0602`). ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Build checks `ALTINNAPP1004`–`ALTINNAPP1012` and `ALTINNAPP1023` flag invalid flows in `process.bpmn`, such as missing targets and conditions on default flows. Gateway loops and unlisted gateway defaults produce warnings. ([#21023](https://github.com/Altinn/altinn-studio/pull/21023), [#21105](https://github.com/Altinn/altinn-studio/pull/21105))
- Validators can use `ValidationIssue.ComponentId` and `RowIndexes` to show an issue beside one component in a repeating group row, even without a `Field`. Required-field errors now appear only on the relevant component. ([#21286](https://github.com/Altinn/altinn-studio/pull/21286))
- Build error `ALTINNAPP0902` flags conflicting deletion settings in `applicationmetadata.json`. Keep only one of `autoDeleteOnProcessEnd` and `preventInstanceDeletionForDays`. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Use `IOnProcessEndedHandler` to read or change instance data after the process ends and before `autoDeleteOnProcessEnd` removes data. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- PDF service task checks in `process.bpmn` ([#21361](https://github.com/Altinn/altinn-studio/issues/21361))
  - a missing layout named by `pdfLayoutName` prevents startup and causes build error `ALTINNAPP1026`
  - without `pdfLayoutName`, `ALTINNAPP1002` warns about self-references or blanks alongside nonblank IDs in `autoPdfTaskIds`
- `copy.sourceInstanceId` identifies the immediate source unless `includedDataValues` preserves an existing value. Use `includeDueBefore`, `includedDataValues` and `includedPresentationTexts` in `copyInstanceSettings` to copy the due date, selected data values and presentation texts. ([#20862](https://github.com/Altinn/altinn-studio/issues/20862), [Altinn/app-lib-dotnet#1882](https://github.com/Altinn/app-lib-dotnet/pull/1882))
- Custom process tasks can use `IProcessTask.DefineStart`, `DefineEnd` and `DefineAbandon` to split work into stages that save progress and retry independently. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))

### Changed

- Signing revokes delegated access before storing the signing PDF. Retrying PDF generation no longer revokes access a second time. ([#21568](https://github.com/Altinn/altinn-studio/pull/21568))
- Breaking: Replace `IPipelineServiceTask` with `IServiceTask` and rename `Define` to `DefineExecute`. For a single operation, keep `Execute` and call `pipeline.Finally(Execute)`. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
- Breaking: Replace `IServiceTask.StepOptions` with timeout, retry and wait settings on individual steps, such as `Stage` or `Finally`. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
- Service tasks display read-only pages from `pages.order` in `ui/<taskId>` throughout execution, including waits and retries. Users can navigate but cannot edit data, submit or run server actions. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#systemoppgaver-viser-sidene-i-ui-mappen-mens-de-kjører), [#21361](https://github.com/Altinn/altinn-studio/issues/21361), [#21362](https://github.com/Altinn/altinn-studio/issues/21362))
- Service task pages show a warning after two consecutive failures or when a step has been failing for 20 seconds. ([#21380](https://github.com/Altinn/altinn-studio/issues/21380))
- Breaking: PDF service tasks no longer generate PDFs from `pages.order`. Set `pdfLayoutName` or provide at least one nonblank ID in `autoPdfTaskIds` to avoid build error `ALTINNAPP1000` and startup failure. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-har-fått-sitt-eget-steg-i-prosessen), [#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Grid cells now show all their text. Remove the deprecated `textOverflow` setting from layouts. ([#21379](https://github.com/Altinn/altinn-studio/pull/21379))
- `GET .../pdf/preview` allows 20 previews per minute across all instances by default. Adjust `PdfGeneratorSettings:PreviewRateLimit` or follow `Retry-After` on `429` responses. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Pass a language to `IPdfService.GeneratePdf` and name the `isPreview` and cancellation token arguments. Custom implementations must also implement `GenerateSubformPdf`. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: `IPdfService.GeneratePdf` and `IPdfGeneratorClient.GeneratePdf` now return `Task<byte[]>`. After awaiting the call, use the bytes directly or wrap them in a `MemoryStream`. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: The app fails to start unless each `subformPdf` task names a subform UI folder with a declared `defaultDataType`. Set `subformUiFolder` in `<altinn:subformPdfConfig>`. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: `subformPdf` tasks and PDF metadata now identify the subform by `subformUiFolder`. `studioctl app upgrade v9` replaces `subformComponentId` and `subformDataTypeId` in the task configuration. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-av-underskjema-bruker-ui-mappen-til-underskjemaet), [#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: Pass `IAppResources` to the `PdfController` constructor if your code creates or extends the controller. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: Replace `SubformPdfContext.ComponentId` with `UiFolder`. Custom `IPdfService` implementations must render subforms at the task URL with `subformUiFolder` and `subformDataElementId` query parameters. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Users with `write` permission can retry custom service tasks. You can remove grants named after the task type from your policy. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- Build check `ALTINNAPP0800` no longer requires task-specific grants such as `confirm` or `reject` for the app owner. Keep `read` and `write`. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- Breaking: The app rejects duplicate hooks at startup or, for hooks that require request state, when they run. Keep one handler per task for each start, end or abandonment hook and one `IOnProcessEndedHandler` per app. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Breaking: Incompatible content types for Fiks Arkiv archive or confirmation records prevent the app from starting. Include `application/xml` in `allowedContentTypes` or leave the list empty. ([#21415](https://github.com/Altinn/altinn-studio/pull/21415))
- With `RemoveHiddenData` enabled, data annotations validate the model after hidden values are cleared. Required fields and non-nullable fields reset to defaults can still fail validation. ([Altinn/app-lib-dotnet#1865](https://github.com/Altinn/app-lib-dotnet/issues/1865))
- XSD validation errors point to the field that failed, such as `/Skjema/melding/gruppe[2]/felt`. ([Altinn/app-lib-dotnet#1859](https://github.com/Altinn/app-lib-dotnet/pull/1859))
- Users now see the copy validator's message on a page when they cannot copy an instance from the inbox. ([Altinn/app-lib-dotnet#1869](https://github.com/Altinn/app-lib-dotnet/pull/1869))
- Breaking: The form shows built-in validation messages in the user's language when a translation exists. `studioctl app upgrade v9` moves overrides such as `DataElementTooLarge` and `pdfPreviewText` to `validation_errors.*` and `pdf.*` keys. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- Breaking: The API now translates `description` for built-in issues with translated text keys. Identify issues by `code`, as some descriptions, including `DataElementTooLarge` on direct uploads, can still be in English. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- Breaking: The form displays `ValidationIssue.Description` literally. Set `CustomTextKey` to reference an app text resource, or run `studioctl app upgrade v9` to move recognized keys. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- Breaking: Handle data API errors as JSON ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
  - the obsolete `POST .../data?dataType=` returns a list of validation issues for `400` responses and problem details for `409` and `413`
  - mismatched data types return problem details
  - `studioctl app upgrade v9` removes `JsonObjectInDataResponse`
- Breaking: Handle attachment `PUT` errors by status and response type ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
  - validation failures, including missing `Content-Disposition` or excessive `Content-Length`, return `400` with `uploadValidationIssues` in `DataPostErrorResponse`
  - oversized bodies detected while reading return `413` with `ProblemDetails`
- Breaking: Remove the `IFrontendFeatures` argument when constructing or extending `DataController`. ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
- `PUT .../process/next` and `POST .../process/resume` return `202 Accepted` when a service task defers or awaits a message. Poll `GET .../process` until it finishes to avoid `409 Conflict`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#systemer-som-bruker-api-et-til-appen-får-nye-svar), [#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Breaking: `PUT .../process/next` waits for a matching submission on the same instance version, but can return `409` with `retrying` once processing starts. Refresh before retrying `409` responses with `processNextState` set to `instanceChanged` or `concurrentTransition`. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: In transitions prepared by `PUT .../process/next`, `IDataClient` calls in `IProcessExclusiveGateway` run as the caller, while gateways after service tasks run in callbacks. To read as the app, use the `IInstanceDataAccessor` passed to `Filter`. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: For transitions prepared by `PUT .../process/next`, look for `Process.GenerateChangeEvent` and `Process.End` spans in the request trace. Exclude unsuccessful transitions when counting completed processes using `Process.End`. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: Exclusive gateways check flows at startup ([#21105](https://github.com/Altinn/altinn-studio/pull/21105))
  - remove conditions from the default, taken only when no other flow matches
  - add missing conditions or designate a default unless only one flow exists or `IProcessExclusiveGateway` chooses
- Paragraph, Alert and Panel text and field descriptions now wrap at about 70 characters per line. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))
- Breaking: Update process hook and service task types ([#21554](https://github.com/Altinn/altinn-studio/pull/21554))
  - `HandlerResult` replaces `HookResult`, with `SuccessfulHandlerResult` and `FailedHandlerResult`
  - `IOnTaskAbandoningHandler` replaces `IOnTaskAbandonHandler` and takes `OnTaskAbandoningContext`
  - `SuccessfulServiceTaskResult`, `FailedServiceTaskResult` and `DeferredServiceTaskResult` replace `ServiceTaskSuccessResult`, `ServiceTaskFailedResult` and `ServiceTaskDeferredResult`
- Breaking: Use the new pipeline stage types, including `StageContext` for `ServiceTaskContext`, `StageResult` for `ServiceTaskStageResult` and `StageExchangeResult` for `ServiceTaskStageExchangeResult`. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
- Breaking: Replace `ServiceTaskPipelineBuilder` with `PipelineBuilder` ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
  - end service task pipelines with `Finally` or `ConcludeOnReplies`
  - end task lifecycle pipelines with `Build()` and do not open mailboxes in them

### Fixed

- A PDF service task whose UI folder lists no page in `order` no longer times out while generating its PDF. ([#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Retrying the end of a payment task no longer stores a duplicate receipt. ([#21560](https://github.com/Altinn/altinn-studio/pull/21560))
- Scheduled instantiation notifications are now suppressed when the callback finds the instance deleted or missing. ([Altinn/app-lib-dotnet#1864](https://github.com/Altinn/app-lib-dotnet/issues/1864))
- Apps exporting directly to Application Insights now send all traces and logs by default. ([Altinn/app-lib-dotnet#1889](https://github.com/Altinn/app-lib-dotnet/pull/1889))
- Submitting no longer fails when a hidden Map component has drawn geometries and `RemoveHiddenData` is enabled. ([Altinn/app-lib-dotnet#1862](https://github.com/Altinn/app-lib-dotnet/issues/1862))
- Copying an instance with `copyInstanceSettings.includeAttachments`
  - preserves attachment tags ([Altinn/app-lib-dotnet#1888](https://github.com/Altinn/app-lib-dotnet/pull/1888))
  - shows previously missing `FileUpload` attachments in repeating group rows ([Altinn/app-lib-dotnet#1894](https://github.com/Altinn/app-lib-dotnet/pull/1894))
- OpenAPI no longer lists `dataGuid` on endpoints that create data. It now shows `instanceOwnerPartyId` as an optional integer query parameter when creating an instance. ([Altinn/app-lib-dotnet#1863](https://github.com/Altinn/app-lib-dotnet/issues/1863))
- Validation messages now ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
  - show text for backend errors such as XSD failures instead of raw keys like `backend.xsd_validation`
  - use the user's language for file upload errors
- The data API's OpenAPI documentation now lists error responses and the correct success status for `POST .../data/type/{dataType}` (`200`). The obsolete `POST .../data?dataType=` still returns `201`. ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
- If `PUT .../process/next` returns `500` because it cannot determine the next task, the instance now stays on the current task. Check whether the action already saved changes before retrying. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Empty fields in `presentationFields` or `dataFields` no longer trigger repeated saves. `DataHelper.GetUpdatedDataValues` omits empty values for keys missing from the instance. ([#21285](https://github.com/Altinn/altinn-studio/pull/21285))
- Apps owned by `ttd` now use the `[org]` rules in `policy.xml` when acting as the service owner. You can remove separate rules for `digdir`. ([#21474](https://github.com/Altinn/altinn-studio/pull/21474))
- OpenAPI now shows `processTasks`, `workflow` and `currentTask.actions` in `PUT .../process/next` responses and omits the nonexistent top-level `actions`. ([#21553](https://github.com/Altinn/altinn-studio/pull/21553))
- Brief outages in Access Management, Correspondence or Register no longer leave delegated signees without rights or notifications. Retries do not send duplicate notifications. ([#21182](https://github.com/Altinn/altinn-studio/pull/21182))

### Removed

- Breaking: Replace `IProcessTask.Start`, `End` and `Abandon` with `DefineStart`, `DefineEnd` and `DefineAbandon`. Stage methods must take `StageContext` instead of `ProcessTaskContext` and return `Task<StageResult>`. ([#21582](https://github.com/Altinn/altinn-studio/pull/21582))
- Breaking: Replace `IPdfService.GenerateAndStorePdf` with `GeneratePdf` and `IInstanceDataMutator.AddBinaryDataElement`. Use `ref-data-as-pdf` and `generatedFromTask` to preserve cleanup when the task restarts. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Update queries, dashboards and alerts to use the `PdfService.GeneratePdf` span in place of `PdfService.GenerateAndStorePdf`. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Move `IOnProcessEndingHandler` and `IProcessEnd` logic to `IOnProcessEndedHandler`, keeping blocking checks in the last task's ending or abandoning hook. When upgrading to v9 preview.18 or later, `studioctl app upgrade v9` converts supported `IProcessEnd` implementations. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#iprocessend-er-erstattet-av-ionprocessendedhandler), [#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Breaking: Replace checks for `WorkflowFailureKind.AcquireConflict` or `acquireConflict` with `processNextState: "instanceChanged"` in `PUT .../process/next` responses. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: Replace `Altinn.App.Api.Models.AppProcessState` with `Altinn.App.Core.Internal.Process.Elements.AppProcessState`. ([#21553](https://github.com/Altinn/altinn-studio/pull/21553))
- Breaking: Replace `PUT .../process/completeProcess` with `PUT .../process/next`, for example when ending a feedback task. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#vi-har-fjernet-processcompleteprocess), [#21562](https://github.com/Altinn/altinn-studio/pull/21562))

## [9.0.0-preview.8] - 2026-10-14

### Changed

- Breaking: Update your SDK and runtime for .NET 11 RC2. Retarget your app to `net11.0`, which `studioctl app upgrade v9` does for supported projects. ([#21108](https://github.com/Altinn/altinn-studio/pull/21108))
- Breaking: Update the workflow engine before upgrading the app libraries. Otherwise `Wait.IsFinalCheck` always returns `false`. ([#20999](https://github.com/Altinn/altinn-studio/pull/20999))
- Breaking: App library methods have dropped the `Async` suffix. `studioctl app upgrade v9` renames calls and implementations such as `IAppOptionsProvider.GetAppOptions` and `IDataListProvider.GetDataList`. ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))

### Fixed

- A waiting service task can now report its own error on the final check, but deferring again returns `wait_expired`. Set `Wait.IsFinalCheck` explicitly in tests that simulate this check. ([#20999](https://github.com/Altinn/altinn-studio/pull/20999))
- PDF tasks using `autoPdfTaskIds` now omit pages and components listed in `excludeFromPdf` in each task's `Settings.json`. ([#21107](https://github.com/Altinn/altinn-studio/issues/21107))

### Removed

- Breaking: Replace `IPdfFormatter` and `pdf/format` with `excludeFromPdf` in the task's `Settings.json` or a custom PDF layout for conditional exclusions. `studioctl app upgrade v9` removes unused formatters and flags the rest. ([#19785](https://github.com/Altinn/altinn-studio/issues/19785))
- Breaking: Replace two-parameter `LayoutEvaluator.RemoveHiddenDataAsync` and synchronous `RemoveHiddenData` calls with `await LayoutEvaluator.RemoveHiddenData(state, rowRemovalOption, evaluateRemoveWhenHidden: false)`. `studioctl app upgrade v9` rewrites asynchronous calls and synchronous calls it can await, and reports the rest. ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))
- Breaking: Replace the three-parameter `IProcessExclusiveGateway.FilterAsync` with `Filter(outgoingFlows, instance, dataAccessor, processGatewayInformation)`. `studioctl app upgrade v9` adds `dataAccessor` to supported implementations, but you must update callers and overridable methods manually. ([#19782](https://github.com/Altinn/altinn-studio/issues/19782))

## [9.0.0-preview.7] - 2026-10-07

### Added

- Process reads now show consecutive failures in `workflow.failedAttempts` and the last resume time in `workflow.resumedAt`. Users see a warning when a transition keeps failing. ([#20670](https://github.com/Altinn/altinn-studio/pull/20670))
- `StartupHelper.GetApplicationId(contentRootPath)` reads the app ID from the host's content root so Swagger and telemetry identify the app correctly when it runs from another directory. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Custom process tasks can check their settings at startup with `IProcessTask.ValidateConfiguration`. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- The app warns at startup about registered service task types outside `Altinn.App.Core` that no task in `process.bpmn` uses. ([#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- Breaking: Build error `ALTINNAPP1003` flags incorrect BPMN elements for built-in tasks and custom tasks with a constant `Type`. Use `<bpmn:serviceTask>` for service tasks and `<bpmn:task>` for other tasks. ([ALTINNAPP1003](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1003/), [#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- PDF checks `ALTINNAPP1000` through `ALTINNAPP1002` now also run for `pdf` tasks incorrectly declared as `<bpmn:task>`. ([#20352](https://github.com/Altinn/altinn-studio/issues/20352))

### Changed

- Breaking: Invalid signing or payment settings prevent the app from starting. For delegated signing, register exactly one matching signee provider and configure a correspondence resource for each staging and production environment. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Breaking: Startup fails if `process.bpmn` is unreadable or a task has a blank or unknown `<altinn:taskType>` or the wrong BPMN element. Match the registered type exactly, including case. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832), [#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- Breaking: When multiple service tasks implement the same interface and declare the same type, the app now runs the last one registered. Remove duplicates or register the intended implementation last. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Breaking: `DataType.EnablePdfCreation` changed from `bool` to `bool?` and is obsolete. Remove C# references and use PDF service tasks, which `studioctl app upgrade v9` creates from supported `enablePdfCreation` metadata. ([#19667](https://github.com/Altinn/altinn-studio/issues/19667))
- Breaking: Invalid JSON in resources the app loads from `config/`, `models/`, `options/` or `ui/` prevents startup. Fix the reported files and restore `config/applicationmetadata.json` if missing. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: The app resolves files relative to the host's content root. Refer to options, layout folders, pages and languages by name, matching case exactly on every operating system, as paths no longer match. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- In `Development`, valid edits to app resources take effect without restarting the app. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Replace `EnabledFor` filters with `true` or `false` under `FeatureManagement` or startup fails. For `IFeatureManager`, add `Microsoft.FeatureManagement.AspNetCore` and call `AddFeatureManagement()`, or switch to `IFrontendFeatures.IsEnabled`. ([#20744](https://github.com/Altinn/altinn-studio/pull/20744))
- Breaking: Implement `IFrontendFeatures.GetDictionary()` in custom providers and use it in place of the obsolete `GetFrontendFeatures()`. ([#20744](https://github.com/Altinn/altinn-studio/pull/20744))
- Breaking: Only named arguments to `IAppResources.GetModelJsonSchema`, `GetPrefillJson` and `GetXsdSchema` need updating. `studioctl app upgrade v9` renames `modelId:` and `dataModelName:` to `dataTypeId:` without changing the value. ([#20745](https://github.com/Altinn/altinn-studio/pull/20745))
- Breaking: Service classes such as `DataClient` and `ApplicationLanguage` are now internal. Inject `IDataClient` or `IApplicationLanguage` instead, and use `studioctl app upgrade v9` to replace supported class references. ([#20746](https://github.com/Altinn/altinn-studio/pull/20746), [#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Implement or mock the new `IAppMetadata` properties `ApplicationMetadata`, `XacmlPolicy` and `ProcessDefinition`, treating shared metadata as read-only. `studioctl app upgrade v9` rewrites awaited calls to the obsolete getters. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Remove `ApplicationMetadata.Client.*` and `ApplicationMetadata.Service.*` span filters from dashboards and queries. The app no longer traces these reads. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: `RequiredValidation`, `ExpressionValidation` and `RemoveHiddenData` now default to `true` in `AppSettings`, where you can disable them. `studioctl app upgrade v9` sets `RemoveHiddenData` to `false` if unset and layouts can hide bound data. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#v9-sletter-data-i-skjulte-felt-som-standard), [#18684](https://github.com/Altinn/altinn-studio/issues/18684))
- Breaking: `IEventsClient.AddEvent` accepts an optional `idempotencyKey` before the cancellation token. Pass the token by name using `cancellationToken:`. ([#20584](https://github.com/Altinn/altinn-studio/pull/20584))
- Look for “Process next: Mark instance as processing” in the workflow list in place of “Process next: acquire”. ([#20848](https://github.com/Altinn/altinn-studio/pull/20848))
- Parties accessible only through a delegated instance no longer appear in party selection. Users can still open the instance directly, and local runs require an updated localtest. ([#20637](https://github.com/Altinn/altinn-studio/issues/20637))
- Breaking: `GetPartyList` and `ValidateSelectedParty` now use the authenticated user. Remove the `userId` argument from calls on `IAuthorizationClient` and `IAuthorizationService`. ([#20637](https://github.com/Altinn/altinn-studio/issues/20637))

### Fixed

- The schema now flags `allowedContributers` and accepts `allowedContributors`, though the app reads both. `studioctl app upgrade v9` renames the old key or flags conflicting lists for you to resolve. ([#20846](https://github.com/Altinn/altinn-studio/pull/20846))
- Startup errors for invalid eFormidling `<altinn:disabled>` values now identify the field and environment. Use `true` or `false`, or leave it blank to enable eFormidling. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Retrying a process transition no longer registers duplicate Altinn events. ([#20584](https://github.com/Altinn/altinn-studio/pull/20584))
- PDFs now use the language selected in the app. Service tasks, process hooks and gateways also receive it through `IInstanceDataAccessor.Language`. ([#20910](https://github.com/Altinn/altinn-studio/pull/20910))
- Creating an instance no longer fails with an internal server error when the start event leads straight to an exclusive gateway with conditions. ([#20910](https://github.com/Altinn/altinn-studio/pull/20910))

### Removed

- Breaking: Delete `AppSettings.BaseResourceFolderContainer` and `AppSettings.DefaultBootstrapUrl` from app configuration and code. ([#18684](https://github.com/Altinn/altinn-studio/issues/18684))
- Breaking: Remove `AppSettings.AppBasePath`, custom paths such as `UiFolder` and related constants such as `JSON_SCHEMA_FILENAME`. Use the folder structure Studio creates under the host's content root. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Replace `POST .../process/start` with the app's instantiation endpoints, which start the process when they create the instance. ([#20903](https://github.com/Altinn/altinn-studio/pull/20903))

### Security

- Breaking: Workflow callbacks now require the original commands and actor. Restart any transition that was in progress during the upgrade, as its next callback will fail. ([#20791](https://github.com/Altinn/altinn-studio/issues/20791))

## [9.0.0-preview.6] - 2026-09-18

### Added

- Breaking: The build fails for invalid `presentationFields` or `dataFields` in `applicationmetadata.json` ([ALTINNAPP0900](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0900/), [ALTINNAPP0901](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0901/), [#20351](https://github.com/Altinn/altinn-studio/pull/20351))
  - for `ALTINNAPP0900`, use unique IDs within each collection for a given data type
  - for `ALTINNAPP0901`, reference only declared data types
- Fiks Arkiv supports ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))
  - ordered case file classifications in `metadata.caseFileClassifications`, including the instance owner
  - an administrative unit in `metadata.caseFileAdministrativeUnit`
  - document `format` and `variant` codes with optional descriptions

### Changed

- Breaking: `AppSettings.EnforceDataTypeTaskId` now defaults to `true`. If writes outside the data type's task return `409 Conflict`, correct the binding or temporarily set the flag to `false`. ([#20474](https://github.com/Altinn/altinn-studio/pull/20474))
- Fiks Arkiv now declares `arkivmelding.xml` and XML attachments as `text/xml`. Check that the receiving archive accepts this media type. ([#20443](https://github.com/Altinn/altinn-studio/pull/20443))
- Process transitions now appear as two workflows, one to claim the instance and one to move it to the next task. ([#20407](https://github.com/Altinn/altinn-studio/pull/20407))
- Breaking: Pass an `IInstanceDataAccessor` in place of `Instance` when calling or implementing `IProcessNavigator.GetNextTask`. Remove the `IServiceProvider` argument when constructing `ProcessNavigator`. ([#20407](https://github.com/Altinn/altinn-studio/pull/20407))
- Breaking: Deployed apps require the Maskinporten client provisioned by Studio at startup. Remove `MaskinportenSettingsFilepath`, `AppSettings.RuntimeSecretsDirectory` and the built-in client's `MaskinportenSettings`, keeping any section used by `Altinn.ApiClients.Maskinporten`. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Local apps can start without a Maskinporten client and pick up credentials without a restart. Use `studioctl app maskinporten set` to supply a client for local testing. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: Apps use platform-provided callback codes. Remove `AppCodes` settings and update studioctl before running locally so the app has a development code at startup. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: Maskinporten traces no longer include `maskinporten.variant`. Remove filters and groupings that use this attribute. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: After a workflow failure, `process/next` returns `409 Conflict` with `resumeRequired` for every action, including `reject`. Call `POST .../process/resume` to retry. ([#20326](https://github.com/Altinn/altinn-studio/pull/20326))
- Breaking: Fiks Arkiv advances when the task concludes, even if `moveToNextTask` was `false`. `studioctl app upgrade v9` removes `moveToNextTask` where possible. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Place an exclusive gateway with at least two outgoing flows immediately after each Fiks Arkiv task or the app fails to start. `studioctl app upgrade v9` flags missing gateways. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Fiks Arkiv follows `successHandling.action` on confirmation and `errorHandling.action` on archive rejection or a nonexistent recipient account. Grant the service owner `reject` if you use the default error action. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: On confirmation, Fiks Arkiv now tries to mark the instance complete by default, which Storage can reject during processing. Set `successHandling.markInstanceComplete` to `false` to skip this request and let the process advance. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Fiks Arkiv omits owner classification unless you add `{ "source": "InstanceOwner" }` to `metadata.caseFileClassifications`. With this setting, shipments fail if the owner has neither an organization number (`ORGNR`) nor a national identity number (`PNR`). ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Replace `IFiksArkivConfigResolver.GetInstanceOwnerClassification` with `GetCaseFileClassifications` and return the configured list for the instance. Pass `CaseFileAdministrativeUnit` as the sixth `FiksArkivDocumentMetadata` argument. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Fiks Arkiv uses UTC for timestamps, dates and years. A submission just after midnight in Norway can have the previous day's date in the archive. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))
- The archive assigns its own identifiers to Fiks Arkiv document objects. The app omits `systemID` from `dokumentobjekt`. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Fiks Arkiv now omits `variantformat` unless you configure `variant`. To keep the previous value, set `variant.code` to `P` and `variant.description` to `Produksjonsformat`. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))

### Fixed

- Fiks IO subscriptions keep receiving messages when a replacement connection fails to open. ([#20446](https://github.com/Altinn/altinn-studio/pull/20446))
- Presentation texts and data values no longer stay empty when an entry for another data type appears first in `presentationFields` or `dataFields`. ([#20351](https://github.com/Altinn/altinn-studio/pull/20351))
- Errors for duplicate `presentationFields` or `dataFields` IDs now identify the file, collection, data type and both conflicting paths. ([#20351](https://github.com/Altinn/altinn-studio/pull/20351))
- Breaking: Update dashboards and alerts to use the corrected signing metric `altinn_app_lib_signing_get_service_owner_party` in place of `altinn_app_lib_singing_get_service_owner_party`. ([#20335](https://github.com/Altinn/altinn-studio/pull/20335))
- Local app startup no longer logs spurious Maskinporten errors. ([#20338](https://github.com/Altinn/altinn-studio/pull/20338))

### Removed

- Breaking: Successful service tasks always advance the process. In place of `ServiceTaskResult.SuccessWithoutAutoAdvance()` or `ServiceTaskSuccessResult.AutoAdvanceProcess`, send once in a separate stage, then poll with `Defer` or wait for a mailbox reply. ([#20493](https://github.com/Altinn/altinn-studio/issues/20493))
- Breaking: Remove `ConfigureMaskinportenClient` and `WithMaskinportenConfig` calls. Add scopes to the provisioned client or use `Altinn.ApiClients.Maskinporten` for a separate identity. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: `MaskinportenSettings` and `JwkWrapper` are now internal. Use `IMaskinportenClient` to request tokens without accessing credentials. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- The failed service task page now offers only “Try again”. Remove any `service_task.back_button` overrides for the former “Go back” button. ([#20326](https://github.com/Altinn/altinn-studio/pull/20326))
- Breaking: Most removed `Altinn.App.Core.Interface` types have `Altinn.App.Core.Internal` replacements, such as `IProfileClient` for `IProfile` and `IAltinnPartyClient` for `IRegister`. `studioctl app upgrade` rewrites these references when upgrading from v7. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Replace `ITaskEvents` manually with task lifecycle handlers in `Altinn.App.Core.Features.Process`. `studioctl app upgrade` flags uses of this interface when upgrading from v7. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Replace `IText` and `TextClient` with `IAppResources.GetTexts(org, app, language)`. `studioctl app upgrade v9` rewrites common `IText` and `GetText` uses, but files with custom implementations or explicit `TextClient` references need manual changes. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Update `IDataClient` calls ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
  - use `DeleteData` with `delay: false` for `DeleteBinaryData`
  - call `UpdateBinaryData(instanceIdentifier, contentType, filename, dataGuid, stream)` with an `InstanceIdentifier` and a `Stream` in place of `org`, `app` and an `HttpRequest`
- Breaking: Read application metadata, policy and process definitions through `IAppMetadata.GetApplicationMetadata`, `GetApplicationXACMLPolicy` and `GetApplicationBPMNProcess`. Remove calls to the corresponding `IAppResources` methods. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: `ValidationIssue.InstanceId` is gone. Use the ID of the instance being validated. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Replace `GET .../process/next` with `GET .../process` to find available actions. Send the selected action to `PUT .../process/next`. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))

## [9.0.0-preview.5] - 2026-09-04

### Added

- Breaking: Build error `ALTINNAPP0800` lists missing service owner permissions in `policy.xml`. After `studioctl app upgrade v9` adds baseline grants where possible, resolve remaining errors and check task actions such as `reject`, deny rules and `ALTINNAPP0801` warnings. ([ALTINNAPP0800](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0800/), [#20062](https://github.com/Altinn/altinn-studio/pull/20062))
- Service tasks can wait for external messages in a mailbox ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
  - use `HandleReplies` to continue or `ConcludeOnReplies` to finish
  - handle timeouts and operator closures with `onClosed`
  - finish early with `ServiceTaskOpeningStageResult.Conclude`
- A mailbox's `Timeout` starts when it opens, with a default limit of 21 days. Keep callback credentials valid throughout the wait, as `ForwardReply` can succeed after expiry even though processing fails permanently. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Resolve `IServiceTaskReplyForwarder` for each message and call `ForwardReply` with the destination mailbox ID as `mailboxId` and the source message ID as `idempotencyKey`. Check `ServiceTaskReplyForwardException.IsTransient` before retrying. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Build errors `ALTINNAPP0702` and `ALTINNAPP0703` flag mailboxes with duplicate or missing reply handlers. Register exactly one handler per mailbox. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))

### Changed

- Breaking: The eFormidling client now ships in `Altinn.App.Core`. Remove any `Altinn.Common.EFormidlingClient` package reference and run `studioctl app upgrade v9` to update namespace imports. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Remove the headers dictionary from `IEFormidlingClient` calls and await `UploadAttachment` without reading a Boolean result. You can now pass an optional `CancellationToken`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- eFormidling now sends shipments as the service owner, including when no user is signed in. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Catch `PlatformHttpException` for failed eFormidling requests. Read `StatusCode` and `Response.Content` instead of parsing `WebException` messages, and check `Response.ContentTruncated` for incomplete responses. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: When building an eFormidling Standard Business Document, use `ArkivmeldingMetadata` and `Dpf` for the former `Arkivmelding` and `DPF` types. The Noark 5 `Arkivmelding` type keeps its name. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: An arkivmelding can now contain multiple registrations, documents, correspondence parties and document objects. Wrap single values in collections when initializing these properties. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: eFormidling status types now belong to `Statuses` ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
  - replace `Content` with `Statuses.Entry`
  - replace `Sort` with `Statuses.SortInfo`
  - replace `Pageable` with `Statuses.PageInfo`
- Breaking: Apps using the built-in eFormidling service must set `EFormidlingClientSettings.BaseUrl` for each environment where the task is enabled. Missing settings prevent startup. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- You can now trace eFormidling requests. Debug logs omit response bodies. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: The Noark 5, Standard Business Document and `Statuses` models are sealed. Use these types directly or wrap them in your own models. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- When a workflow callback gets a platform `403`, the log names the organization and suggests service owner permissions to check in `config/authorization/policy.xml`. Look for `authorization.service_owner.denied` in callback traces. ([#20089](https://github.com/Altinn/altinn-studio/pull/20089))
- Breaking: Finish active service task workflows before upgrading from preview.4. Pending steps from that preview fail permanently on preview.5, even if the pipeline is unchanged. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Remove names from `pipeline.Stage` calls and update dashboards for operation names such as `ExecuteServiceTask: 0`. Stage IDs now depend on position, so finish active workflows before inserting, removing or reordering stages. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Use the builder passed to `Define` to construct a service task pipeline. Apps can no longer instantiate `ServiceTaskPipelineBuilder`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Service tasks and reply handlers can no longer return custom subclasses of result types. Use factory methods such as `Success`, `Completed` or `FailedRetryable`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: `IDataClient.GetBinaryData` now throws `PlatformHttpException` for missing data. Check for `HttpStatusCode.NotFound` instead of testing for `null`. ([#19923](https://github.com/Altinn/altinn-studio/issues/19923))
- Breaking: Fiks Arkiv waits up to seven days for confirmation and stores the receipt as `confirmationRecord`. Let waiting instances finish before upgrading, then remove feedback tasks used only to wait for receipts. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#eformidling-og-fiks-arkiv-trenger-ikke-lenger-et-tilbakemeldingssteg), [#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Fiks Arkiv fails on an unreadable receipt or after seven days without one. Check whether the archive received the record before retrying. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Fiks IO uses `klientKorrelasjonsId` for the reply address. Read the instance URL from the recipient reference in the arkivmelding and rename `IFiksArkivConfigResolver.GetCorrelationId` to `GetInstanceReference`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace `IFiksArkivResponseHandler` with the optional `IFiksArkivMessageHandler` ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
  - register it with `WithMessageHandler<T>()`
  - use `message.MessageId` in `HandleMessage` to prevent duplicate side effects on retry
  - let the task advance the process because `process/next` returns `409 Conflict` from the handler
- Breaking: Track Fiks Arkiv replies in service task traces. Update dashboards that rely on the removed response handler and `process/next` spans. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace `IFiksArkivHost` with the Fiks Arkiv service task to send archive records. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))

### Fixed

- Disposing the stream from `IDataClient.GetBinaryData` or `IPdfGeneratorClient.GeneratePdf` now closes the HTTP response, as it already did for `GetBinaryDataStream`. ([#19857](https://github.com/Altinn/altinn-studio/issues/19857))
- `IEFormidlingClient.CreateMessage` and `GetMessageStatusById` now report an error for empty or malformed JSON responses instead of returning `null`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Rejected eFormidling shipments and status checks now show the integration point's explanation and stop retrying. The app still retries timeouts, rate limits and server errors. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: An unset `Basisregistrering.ArkivertDato` no longer produces an archive date of `0001-01-01`. Handle `null` when reading the date. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- An arkivmelding now lists elements in the order required by Noark 5 and writes `journaldato` as a date without a time. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- The eFormidling client no longer drops the last path segment of a `BaseUrl` without a trailing slash. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))

### Removed

- Breaking: For capabilities, conversations, subscriptions, bulk status checks and outgoing message searches, use the integration point's REST API instead of `IEFormidlingClient`. Replace the removed `Capabilities`, `Conversation` and `CreateSubscription` models. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Replace calls to `Altinn.EFormidlingClient.Extensions.HttpClientExtension` with `HttpClient.SendAsync` and set headers on the `HttpRequestMessage`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Remove `WithResiliencePipeline` and `FiksIOConstants.UserDefinedResiliencePipelineId` from Fiks IO configuration and supply your own retry policy for direct `IFiksIOClient.SendMessage` calls, which make one attempt. The workflow engine retries transient Fiks Arkiv send failures. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace `Altinn.App.Core.Interface.IData` with `Altinn.App.Core.Internal.Data.IDataClient`. ([#19922](https://github.com/Altinn/altinn-studio/issues/19922))

## [9.0.0-preview.4] - 2026-08-11

### Added

- Service tasks can wait with `ServiceTaskResult.Defer(delay, reason)` up to `ProcessStepOptions.WaitBudget`. Save changes in a separate stage before deferring and read the reason in `workflow.waitingReason`. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- `ServiceTaskContext` exposes retry and wait details through `Attempt` and `Wait`. Use `StepId` as an idempotency key for a single external call across retries. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Service tasks can save progress between stages using `IPipelineServiceTask.Define` with `Stage` and `Finally`. Keep stage names unchanged while workflows are active or their callbacks can fail permanently. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Build error `ALTINNAPP0700` flags `IServiceTask` implementations that override `IPipelineServiceTask.Define`. Implement `IPipelineServiceTask` directly to define your own pipeline. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Use `ServiceTaskContext.ExecutionReferenceTime` to give a service task the same timestamp on every retry. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Build error `ALTINNAPP0701` flags an incomplete `AddEFormidling()` registration. Add `.WithMetadata<T>()` or explicitly discard the result if you supply your own `IEFormidlingService`. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- While eFormidling waits for delivery confirmation, the process's waiting reason shows the latest shipment status. The instance records `eFormidlingShipmentStatus` when polling ends. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

### Changed

- Breaking: Register eFormidling with `AddEFormidling().WithMetadata<T>()`, adding `WithReceivers<T>()` for custom receivers and `WithConfig(...)` for custom settings. `studioctl app upgrade v9` converts `AddEFormidlingServices` and `AddEFormidlingServices2` calls. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- Breaking: The eFormidling task now waits for delivery confirmation. Let waiting instances finish before upgrading, then remove feedback tasks flagged by `studioctl app upgrade v9` if they only wait for receipts. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#eformidling-og-fiks-arkiv-trenger-ikke-lenger-et-tilbakemeldingssteg), [#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- The eFormidling task fails if delivery is rejected or the shipment expires after about two hours. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#eformidling-og-fiks-arkiv-trenger-ikke-lenger-et-tilbakemeldingssteg), [#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Custom `IEFormidlingService` implementations must add `GetEFormidlingShipmentStatus` and accept a `CancellationToken` on both methods. Return `Pending` while awaiting delivery, `Delivered` on success or `Failed` for permanent failure. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- The app checks eFormidling at startup. Register enabled tasks and correct any missing settings or unknown data types listed in the startup error. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- Breaking: Read `PlatformHttpException.Response` as a `PlatformHttpResponse` with text in `Content`. `studioctl app upgrade v9` migrates `CreateAsync` calls to `Create`, updates constructors and flags calls that need manual changes. ([#19795](https://github.com/Altinn/altinn-studio/issues/19795))
- `PlatformHttpException` redacts sensitive headers, describes binary responses by type and size, and limits text to 16,384 characters. Check `ContentTruncated` for incomplete responses. ([#19795](https://github.com/Altinn/altinn-studio/issues/19795))
- Breaking: Supply both `WorkflowId` and `StepId` as `Guid` values when constructing a `ServiceTaskContext`, including in tests. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: eFormidling hooks now receive `IInstanceDataAccessor` in place of `Instance`. `studioctl app upgrade v9` rewrites supported `IEFormidlingMetadata` and `IEFormidlingReceivers` signatures, but update `IEFormidlingService.SendEFormidlingShipment` manually. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Breaking: Update custom Fiks Arkiv implementations manually ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
  - pass the execution reference time and data accessor to `GeneratePayload`
  - implement `ValidateConfiguration`
  - accept the accessor in `GetArchiveDocumentMetadata` and `GetRecipient`
- Breaking: Update `IFiksArkivHost.GenerateAndSendMessage` to take the message type, sender reference, execution reference time and active `IInstanceDataMutator`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Fiks Arkiv retries now keep the original archive dates. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Maskinporten token requests can use issuer information from startup without waiting for a new lookup. ([#19653](https://github.com/Altinn/altinn-studio/issues/19653))

### Fixed

- Maskinporten requests no longer wait ten seconds each when issuer discovery fails. The client uses `Authority` as a fallback, including when `issuer` is missing or empty. ([#19653](https://github.com/Altinn/altinn-studio/issues/19653))
- Cancelling a token request no longer stops Maskinporten metadata refreshes. ([#19653](https://github.com/Altinn/altinn-studio/issues/19653))
- eFormidling delivery confirmation no longer advances the process twice. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

### Removed

- Breaking: `DefaultEFormidlingService` is now internal. Register your own `IEFormidlingService` to customize delivery. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Remove eFormidling reminder subscriptions. The service task now checks delivery itself. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Apps no longer expose `POST /api/v1/eventsreceiver` or support `IEventHandler`, `IEventsSubscription` and `IEventSecretCodeProvider`. Move timers to service tasks or provide an endpoint for incoming events. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

## [9.0.0-preview.3] - 2026-07-29

### Added

- Correspondence notifications support multiple custom recipients ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - chain `WithRecipientOverride` or pass a list to `WithRecipientOverrides`
  - set `OverrideRegisteredContactInformation` to `true` to notify only custom recipients and skip registered contacts
- When retrying a single-recipient correspondence request ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - reuse the same nonempty key via `CorrespondenceRequest.IdempotentKey` or `WithIdempotentKey(Guid)`
  - rebuild each attachment with a fresh stream
  - for duplicates, catch `CorrespondenceRequestException` with `409 Conflict` and treat the correspondence as already sent
- `MaskinportenTokenRequest` lets you specify `consumer_org`, `resource` and system user `authorization_details` when requesting tokens or configuring Maskinporten authorization for an HTTP client. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Changed

- Breaking: `CorrespondenceNotification.CustomRecipient` is now a list called `CustomRecipients`. `studioctl app upgrade v9` converts object initializers, but check repeated `WithRecipientOverride` calls because they now keep every recipient. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: `WithResourceId` now returns `ICorrespondenceRequestBuilderSendersReference`. `studioctl app upgrade v9` replaces references to `ICorrespondenceRequestBuilderSender`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Custom `ICorrespondenceRequestBuilder` implementations must add `WithIdempotentKey(Guid)`, even if they never retry requests. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Custom `ICorrespondenceNotificationBuilder` implementations must add `WithRecipientOverrideIfConfigured`, `WithRecipientOverrides` and `WithOverrideRegisteredContactInformation`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: `CorrespondencePayloadBase` now has an internal constructor. Use `SendCorrespondencePayload` with a request or `GetCorrespondenceStatusPayload` with a correspondence ID, and pass a non-null authentication method to either. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Custom `IMaskinportenClient` implementations must implement the `MaskinportenTokenRequest` overloads of `GetAccessToken` and `GetAltinnExchangedToken`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Breaking: Maskinporten traces can include the consumer organization, resource and system user identifiers. Review telemetry filters for attributes such as `maskinporten.consumer_org` and `maskinporten.systemuser_external_ref`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Breaking: Maskinporten now sorts scopes and removes duplicates. Supply at least one nonblank scope to avoid `ArgumentException` when registering authorization or requesting a token. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Maskinporten token requests now reject URI fragments in `Resource` and invalid characters or more than 255 characters in `MaskinportenSystemUser.ExternalRef` before sending the request. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Fixed

- Maskinporten token requests and Altinn token exchanges time out after 30 seconds. Cancelling a request now raises `OperationCanceledException`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Maskinporten debug logs no longer expose the grant assertion signature. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Removed

- Breaking: Correspondence payloads now take `CorrespondenceAuthenticationMethod.Default()` or `.Custom(factory)` in place of `CorrespondenceAuthorisation` and token factories ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - `studioctl app upgrade v9` updates supported constructor calls
  - grant the default client `altinn:serviceowner/instances.read` and `altinn:serviceowner/instances.write`
- Breaking: Correspondence no longer supports these fields ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - remove `Sender` from requests. `GetCorrespondenceStatusResponse.Sender` remains available
  - remove `AllowSystemDeleteAfter` and `RequestedSendTime` from requests and responses
  - `studioctl app upgrade v9` removes recognized property assignments in initializers and the corresponding builder calls
- Breaking: Replace `WithRecipientToOverride` and `WithCorrespondenceNotificationRecipients` ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - build recipients on `ICorrespondenceNotificationOverrideBuilder` with `WithOrganizationNumber`, `WithNationalIdentityNumber` or contact details
  - add them on `ICorrespondenceNotificationBuilder` with `WithRecipientOverride` or `WithRecipientOverrides`
- Breaking: Replace `CorrespondenceNotification.CustomNotificationRecipients` and its `CorrespondenceNotificationRecipientWrapper` objects with a single list of recipients in `CorrespondenceNotification.CustomRecipients`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Remove `CorrespondenceNotificationRecipient.IsReserved`, which the client never sent. Set `CorrespondenceRequest.IgnoreReservation` only if you intend to override recipients' reservations against digital communication. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: `ICorrespondenceAttachmentBuilder.WithData` now requires a stream. `studioctl app upgrade v9` wraps byte payloads in a `MemoryStream` and flags calls it cannot convert. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Remove `CorrespondenceAttachment.DataLocationType` and `WithDataLocationType`. `studioctl app upgrade v9` updates object initializers and builder calls. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Replace `UseMaskinportenAuthorisation` and `UseMaskinportenAltinnAuthorisation` with `UseMaskinportenAuthorization` and `UseMaskinportenAltinnAuthorization`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

## [9.0.0-preview.2] - 2026-07-01

### Added

- The workflow engine can retry individual steps in process transitions and service tasks. Make process hooks and service tasks idempotent so retries cannot duplicate external actions. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Use `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, `IOnTaskAbandonHandler` and `IOnProcessEndingHandler` to run code when a task starts, ends or is abandoned, or when the process is about to end. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Backend code can read global page settings as `GlobalPageSettings` with `IAppResources.GetGlobalUiSettings()`. ([#19123](https://github.com/Altinn/altinn-studio/pull/19123))

### Changed

- Breaking: Process transitions now require the workflow engine and service owner `write` access on every task. Check `policy.xml` after `studioctl app upgrade v9` adds baseline grants where possible. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Breaking: `IServiceTask` moved to `Altinn.App.Core.Features.Process`, and `studioctl app upgrade v9` updates imports. Return a `ServiceTaskResult` indicating success or whether the workflow engine can retry a failure. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Breaking: To keep routing rejected tasks through `reject`, replace `FailedContinueProcessNext()` with `ServiceTaskResult.Success("reject")`. Both failure results now stop the process from advancing. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Breaking: The app libraries now use `Microsoft.OpenApi` 2. Update direct references and replace `Microsoft.OpenApi.Models` imports with `Microsoft.OpenApi`, which `studioctl app upgrade v9` does in `Program.cs`. ([#19118](https://github.com/Altinn/altinn-studio/pull/19118))

### Fixed

- PDFs now respect `hideAppNameInPdf` in the global `ui/Settings.json` file. ([#18402](https://github.com/Altinn/altinn-studio/issues/18402))

### Removed

- Breaking: Replace `IProcessTaskStart`, `IProcessTaskEnd` and `IProcessTaskAbandon` with `IOnTaskStartingHandler`, `IOnTaskEndingHandler` and `IOnTaskAbandonHandler`, respectively. For later v9 previews, `studioctl app upgrade v9` migrates supported hooks using the newer `IOnTaskAbandoningHandler` name. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))

## [9.0.0-preview.1] - 2026-06-08

### Added

- `Altinn.App.Api` includes the app frontend, so apps serve the version that ships with their backend. ([#18947](https://github.com/Altinn/altinn-studio/pull/18947))

### Changed

- Breaking: Reserve `MaskinportenSettings` and the default `IMaskinportenClient` for the client Studio provisions, though you can set `authority`. Use separate settings and HTTP client registrations for custom credentials. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781))

### Removed

- Breaking: `EformidlingStatusCheckEventHandler` is gone and `EformidlingStatusCheckEventHandler2` is internal. Use `AddEFormidlingServices` or `AddEFormidlingServices2` instead of registering the handlers yourself. ([Altinn/app-lib-dotnet#1143](https://github.com/Altinn/app-lib-dotnet/issues/1143))
- Breaking: `Altinn.App.Core` no longer includes `Altinn.ApiClients.Maskinporten`. Reference the package directly if you still need it or use the built-in `IMaskinportenClient`. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781))
- Breaking: Remove `AddMaskinportenJwkTokenProvider` calls and replace `IMaskinportenTokenProvider`, `MaskinportenJwkTokenProvider` and `IX509CertificateProvider` with `IMaskinportenClient`. Register a JWK in Maskinporten if you used a certificate. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781), [Altinn/app-lib-dotnet#1143](https://github.com/Altinn/app-lib-dotnet/issues/1143))
