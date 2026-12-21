# Changelog

All notable changes to the Altinn app backend packages and the app frontend will be documented in this file.
Folders in `src/App` with their own `CHANGELOG.md` are released separately.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Entries should describe only user-facing functionality in clear, user-friendly language; omit implementation details that do not affect how people use the product.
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
- Breaking: The v9 app libraries now name spans by area and operation, such as `process.get_next_elements`. Update queries, dashboards and alerts to match the new names and keep the old names for v8 apps. ([Span name mapping](https://github.com/Altinn/altinn-studio/pull/22686), [#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- When users can read stored PDFs (`ref-data-as-pdf`), the app renders `pdf` and `subformPdf` previews with the service owner’s permissions. Other previews use the user’s permissions, and `authContext` still reflects the current task. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-viser-det-tjenesteeieren-kan-se), [#22259](https://github.com/Altinn/altinn-studio/issues/22259))
- Breaking: the `PdfController` constructor takes an `IAppMetadata` and an `IDataElementAccessChecker`. Pass both if your code creates or extends the controller. ([#22259](https://github.com/Altinn/altinn-studio/issues/22259))

### Fixed

- Rendering a PDF no longer saves what `ProcessDataRead` changed in a subform entry. ([#22259](https://github.com/Altinn/altinn-studio/issues/22259))
- The app no longer skips calculations at task start or data cleanup at task end for data types with `actionRequiredToRead`. ([#22257](https://github.com/Altinn/altinn-studio/issues/22257))

### Removed

- Breaking: Replace obsolete APIs ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
  - `studioctl app upgrade v9` replaces awaited `IAppMetadata` getters with properties
  - use `IDataClient.GetFormData(instance, dataElement)` and `GetBinaryData(instanceOwnerPartyId, instanceGuid, dataId)`
  - replace `UserActionResult.AddUpdatedDataModel` with `await context.DataMutator.ReplaceFormData(dataElementIdentifier, model)`
  - inject `IAuthenticationContext` instead of `UserHelper`
  - replace `ValidationIssue.CustomTextParams` with `CustomTextParameters` keyed by variable name
- Breaking: Remove the `user` argument when constructing `UserActionAuthorizerContext` and read `Authentication` instead of `User`. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))

## [9.0.0-preview.19] - 2026-12-18

### Added

- `deployment/app.yaml` supports per-environment settings ([#22654](https://github.com/Altinn/altinn-studio/pull/22654))
  - `identity` selects the workload identity
  - `routes` adds paths on the owner's host outside `/<org>/` and reserved runtime paths
  - `health` and `shutdown` control probe and shutdown timing
  - `scaling.vertical.fixed` sets guaranteed CPU and memory per replica
- `activity.SetAlwaysSample()` marks a span so that the runtime's collectors keep its whole trace, for rare work where each case matters. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- The app loads settings for each service provisioned by the platform into `IConfiguration`. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))

### Changed

- Breaking: Move deployment settings from `deployment/values*.yaml` to `deployment/app.yaml` with `studioctl app upgrade v9`. New apps use runtime defaults without a deployment file. ([#22654](https://github.com/Altinn/altinn-studio/pull/22654))
- Breaking: Apps export telemetry only over OpenTelemetry (OTLP), and runtime collectors forward it to Application Insights. Outside the runtime or `studioctl`, set `OTEL_EXPORTER_OTLP_ENDPOINT` to your collector’s address or the app exports nothing. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Update queries and alerts for renamed span, log and resource attributes such as `altinn.instance.guid`, `altinn.process.task.id` and `enduser.id`. The `Telemetry.Labels` constants already use the new values. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Runtime collectors now sample traces. Remove `OTEL_TRACES_SAMPLER` and custom samplers in `RegisterCustomAppServices`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Query the `Altinn.App` meter for metrics such as `altinn.app_lib.instances.created` and use `error.type` for failures. Keep the old metric names and `result` for v8 apps. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Read the app version from `service.version`. Remove `AppSettings:AppVersion` and version references on `Telemetry.ActivitySource` and `Telemetry.Meter`, then pass only `AppIdentifier` to the `Telemetry` constructor. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Runtime settings for platform addresses and secrets override `appsettings.json` and environment variables. To avoid startup failure, register custom configuration providers before calling either `AddAltinnAppServices` or `ConfigureAppWebHost`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Apps load `appsettings.Local.json` only in `Development`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Handle missing secrets explicitly. `IConfiguration` returns `null` where `ISecretsClient` threw an exception. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Health endpoints ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
  - `/health/startup` reports whether the app has started
  - `/health/ready` includes checks tagged `ready`
  - `/health/live` includes checks tagged `live`
  - `/health` runs every app-defined check, tagged or untagged
- Deployed apps remain unready until the platform supplies a usable Maskinporten private key and workflow callback codes of at least 32 bytes each with unique IDs. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- `http.server.request.duration` no longer counts health probes, and no longer has the token's client ID. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Collectors receive ASP.NET Core logs at `Warning` or higher. The console still shows lower levels. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- In Application Insights, v9 apps ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
  - omit logs below `Warning` by default
  - show only sampled requests, so use metrics for totals
  - include a leading slash in request paths, as in `POST /{org}/{app}/instances`

### Fixed

- `altinn.app_lib.processes.ended` and `altinn.app_lib.processes.duration` record process completions and durations again. `altinn.app_lib.processes.started` now counts a process only after its start is saved successfully. ([#20672](https://github.com/Altinn/altinn-studio/issues/20672))
- `altinn.app_lib.data.patched` records form data patch requests again, counting each request once and recording `error.type` on failures. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Request spans now include `altinn.instance.guid`, so searching traces by instance also finds requests for that instance. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))

### Removed

- Breaking: Remove `SimpleTableEnabled` and replace `AddToList` and model-backed `SimpleTable` components with `RepeatingGroup`. For `SimpleTable` rows from external sources, use `List` with `secure: true` and an `IInstanceDataListProvider`. ([#22046](https://github.com/Altinn/altinn-studio/issues/22046))
- Breaking: Replace the Application Insights SDK with `ILogger`, `ActivitySource` or `Meter` and port processors to OpenTelemetry. `studioctl app upgrade v9` removes `ApplicationInsights`, `UseOpenTelemetry` and `UseOpenTelemetryCollector` settings and flags code using `IdentityTelemetryFilter` or `HealthTelemetryFilter`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: `LoadAppConfig()` is removed, with `RUNTIME_APP_SECRETS_DIR` and the JSON files the app read from it, since v9 sets up the app's configuration itself. `studioctl app upgrade v9` removes the call. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Remove `AddAzureKeyVaultAsConfigProvider()`, declare shared secrets in `deployment/app.yaml` and replace `ISecretsClient` reads with configuration reads such as `configuration["Section:Key"]` for `Section--Key`. `studioctl app upgrade v9` migrates supported uses and flags the rest. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Breaking: Local runs no longer read `App/secrets.json`. Move development secrets to .NET user secrets or `appsettings.Local.json`. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Breaking: The platform proxy supplies the subscription key and platform access token ([#21765](https://github.com/Altinn/altinn-studio/issues/21765))
  - remove `PlatformSettings.SubscriptionKey`, `IAccessTokenGenerator`, `platformAccessToken` arguments and the `PlatformAccessToken` header
  - `studioctl app upgrade v9` removes obsolete settings and recognized subscription key header assignments, then flags remaining uses
- Breaking: Remove `JWTCookieAuthentication` and `AddJwtCookie` registrations. Replace `JwtTokenUtil` with `IAuthenticationContext.Current` for the caller and `Current.Token` for the token. ([#22656](https://github.com/Altinn/altinn-studio/pull/22656))
- Breaking: Remove registrations for `Altinn.App.Api.Infrastructure.Health.HealthCheck` and references to `default_health_check`. Use `/health` without the default check. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))

### Security

- Request authentication ([#22656](https://github.com/Altinn/altinn-studio/pull/22656))
  - the bearer token takes precedence over the runtime cookie for authentication, `IAuthenticationContext.Current` and platform calls
  - apps accept runtime cookies split into chunks
  - apps ignore the `.ALTINNTOKEN` cookie
- App libraries no longer log national identity numbers, usernames, email addresses, party URN values, signees, signing documents, platform request and response bodies or Fiks Arkiv records directly. User IDs, party UUIDs and exceptions containing response bodies can still appear. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))

## [9.0.0-preview.18] - 2026-12-16

### Added

- Build warnings when the service owner generates PDFs ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-viser-det-tjenesteeieren-kan-se), [#22259](https://github.com/Altinn/altinn-studio/issues/22259))
  - `ALTINNAPP0802` flags restricted data in PDFs that lack the same read action
  - `ALTINNAPP0803` flags `authContext` expressions
  - `ALTINNAPP0804` flags `ProcessDataRead` and options providers that can block generation by requiring a signed-in user
- Build warning `ALTINNAPP0807` flags reads of `HttpContext.User` or the `Authorization` header outside controllers, filters, middleware and top-level statements in `Program.cs`. Use `IAuthenticationContext.Current` instead. ([ALTINNAPP0807](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0807/), [#22435](https://github.com/Altinn/altinn-studio/issues/22435))
- Build warning `ALTINNAPP1100` for a `ValidationIssue` that fails validation at runtime: `RowIndexes` without `ComponentId`, or `Field` without `DataElementId` outside files with an `IFormDataValidator` or `IDataElementValidator`, whose issues get the data element they validate. ([ALTINNAPP1100](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1100/), [#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- `AppSettings.CacheFormDataInWorkflowState` caches form models in workflow state. The dashboard shows changes when caching is on and encryption is off, as in development by default. ([#22189](https://github.com/Altinn/altinn-studio/pull/22189))
- `AppSettings.EncryptWorkflowEngineData` encrypts workflow state, command payloads and mailbox messages by default outside development, including in TT02. The request context remains readable. ([#22187](https://github.com/Altinn/altinn-studio/issues/22187))
- New setting `requiredIndicatorStyle` marks required fields with `*` and a banner that explains it, instead of the "Må fylles ut" tag. Set it to `asterisk` in `App/ui/Settings.json` for the whole app, or under `pages` in `App/ui/<folder>/Settings.json` for a task or subform. ([#22356](https://github.com/Altinn/altinn-studio/issues/22356))
- With `RemoveHiddenData` off, enable `AppSettings.ValidateWithoutHiddenData` to exclude hidden values from built-in data annotation and XSD validation while keeping them in storage. Custom validators opt in separately. ([Altinn/app-lib-dotnet#1913](https://github.com/Altinn/app-lib-dotnet/issues/1913))
- Multiple `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, `IOnTaskAbandoningHandler` or `IOnProcessEndedHandler` implementations run in registration order. Register each type once per hook to avoid startup failure. ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))
- Handlers in one hook step ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))
  - share a `StepId`, so use distinct idempotency keys for calls to the same receiver
  - use the first specified `StepOptions`
  - stop on failure and all run again on retry

### Changed

- Breaking: To let users go back before paying, list `reject` in the payment task's BPMN actions. Otherwise Back now runs payment validation and returns HTTP 409 until payment is complete. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- Breaking: Each payment must belong to the current task. Give successive payment tasks separate `paymentDataType` values so a paid record from an earlier task cannot block the next payment. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- Breaking: Finish active workflows before upgrading, even with `EncryptWorkflowEngineData` disabled. Older previews cannot read encrypted state, and retries across versions can duplicate the next step or fail to resume a saved service task. ([#22187](https://github.com/Altinn/altinn-studio/issues/22187), [#22177](https://github.com/Altinn/altinn-studio/pull/22177))
- Breaking: `ALTINNAPP1016` is now a build error. Remove legacy `allowedContributers` and set `allowedContributors` to `["app:owned"]` for payment and signee state data types and the signature data type of every task with `signatureConfig`. ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
- Breaking: `ALTINNAPP1032` requires `actionRequiredToRead` and `actionRequiredToWrite` for signatures in any `signatureConfig` and signee states on signing tasks ([#22200](https://github.com/Altinn/altinn-studio/pull/22200), [#22207](https://github.com/Altinn/altinn-studio/pull/22207))
  - reserve writes for the service owner. User read access is optional
  - `studioctl app upgrade v9` fills missing actions and sets app ownership
- Breaking: `ALTINNAPP1031` checks each signing task's `signatureDataType` ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
  - set `minCount` above zero
  - use a separate `signatureDataType` if earlier signatures could count toward `minCount`
  - list the task in `taskIds` or enable `runDefaultValidator`
  - `studioctl app upgrade v9` fixes or flags `minCount`
  - suppress only with equivalent validation
- Breaking: `ALTINNAPP1033` rejects shadow fields on form data bound to the task that signs it. Move temporary values to an unsigned model and remove `appLogic.shadowFields` from the signed one. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- Breaking: In workflow callbacks, replace HTTP user lookups with `IAuthenticationContext.Current` (`ALTINNAPP0805`) and handle `Authenticated.App` when checking the caller's identity (`ALTINNAPP0806`). `studioctl app upgrade v9` rewrites common user ID lookups. ([ALTINNAPP0805](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0805/), [ALTINNAPP0806](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0806/), [#22435](https://github.com/Altinn/altinn-studio/issues/22435))
- Breaking: When a task signs its own form data, replace the `SigningActions` sign button with an `ActionButton` using `sign`. Calling `sign` through `POST .../actions` returns `409` with `SignBySubmitting`. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- Breaking: `GetCleanAccessor()` and validators using `ShouldRunAfterRemovingHiddenData` omit hidden repeating group rows marked for removal and unchecked `Checkboxes` rows with a `checked` binding ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22502](https://github.com/Altinn/altinn-studio/issues/22502))
  - report issues using cleaned row indexes
  - map paths with `ToOriginalField` and read original values through `GetOriginalAccessor()`
- Breaking: Expression validation and validators using `ShouldRunAfterRemovingHiddenData` now check values kept by `removeWhenHidden: false`. Make those values valid or remove the setting to prevent blocked submissions. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22555](https://github.com/Altinn/altinn-studio/pull/22555))
- For validators using cleaned data, the app maps `Field` and `RowIndexes` back to the original rows. For unknown components, mismatched index counts or rows it cannot map, it clears `ComponentId` and `RowIndexes` but keeps `Field`. ([#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: Custom `IInstanceDataAccessor` implementations must add `TranslateTextKey` and change `GetCleanAccessor()` to take no arguments and return `ICleanInstanceDataAccessor`. Update mocks that use either method. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- A validation issue with `customTextKey` and no `description` gets a `description` whose data model variables are read in the issue's data element and row. ([#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: Validation returns `500` for `RowIndexes` without `ComponentId`, `Field` without `DataElementId`, or a `DataElementId` that does not belong to the instance. `IFormDataValidator` and `IDataElementValidator` fill in missing `DataElementId` values automatically. ([ALTINNAPP1100](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1100/), [#22266](https://github.com/Altinn/altinn-studio/pull/22266), [#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Breaking: Remove `language` from implementations of `IValidationService.ValidateInstanceAtTask` and `ValidateIncrementalFormData` and use the data accessor's `Language`. `studioctl app upgrade v9` updates supported calls and flags unresolved ones. ([#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Breaking: The `TooFewDataElementsOfType` and `TooManyDataElementsOfType` validation issues no longer have the data type in `field`. It is in `customTextParameters.dataType`. ([#22266](https://github.com/Altinn/altinn-studio/pull/22266))
- Breaking: Update the workflow engine to support collection event streams or requests can time out. Requests to create instances, advance processes or resume failed tasks now return as soon as work finishes. ([#21977](https://github.com/Altinn/altinn-studio/pull/21977))
- Build check `ALTINNAPP0002` reports invalid JSON anywhere in `config/applicationmetadata.json`, such as the number `01` or text after the last `}`, which the app cannot start with. ([#22392](https://github.com/Altinn/altinn-studio/pull/22392))
- Breaking: Service task steps fail if Storage cannot save `callerResult`, even when no data changes. Update Storage and localtest to support these saves and let retries check whether an earlier save succeeded. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177), [#22336](https://github.com/Altinn/altinn-studio/pull/22336))
- Breaking: Service task steps now require the service owner's identity to save their result, even if a custom token has write permission. Remove conflicting `OverrideAuthenticationMethod` calls. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177))
- Instance creation now limits each step to 20 seconds per attempt and 30 seconds of retries. An initial service task keeps its own limits. ([#22145](https://github.com/Altinn/altinn-studio/issues/22145))
- When a handler fails in a process hook step, the step's error message now starts with the handler's class name. A handler that read a missing or changed data element still gives the read error, without the name. ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))

### Fixed

- Early payment confirmation returns `409` with `PaymentNotCompleted` and leaves the form usable. Full validation checks the stored status, while callers with read access can refresh it with `GET /payment`. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- If instance creation fails before the instance is ready, the app tries to delete it using the caller's `delete` permission. Retry creation when the response says `recommendedAction: retryInstanceCreation`. ([#22145](https://github.com/Altinn/altinn-studio/issues/22145))
- Notification orders
  - SMS defaults to `SendingTimePolicy.Daytime`. Allow overnight delivery with `allowSendingAfterWorkHours: true` at instantiation or `SendingTimePolicy.Anytime` through `INotificationOrderClient` ([#22522](https://github.com/Altinn/altinn-studio/issues/22522))
  - `INotificationOrderClient` treats an omitted `RequestedSendTime` or a local or UTC time up to one minute ahead as “send now”, subject to policy ([#22527](https://github.com/Altinn/altinn-studio/issues/22527))
- Removing hidden data at the end of a task no longer deletes the wrong repeating group rows when a group has more than 10 rows and the app runs without ICU, such as on Alpine without `icu-libs`. ([#22505](https://github.com/Altinn/altinn-studio/pull/22505))
- Deleting a data model no longer clears the data values and presentation texts derived from it. ([#22189](https://github.com/Altinn/altinn-studio/pull/22189))
- With `RemoveHiddenData` or `ValidateWithoutHiddenData` enabled, XSD validation checks a copy without hidden data. Required elements, defaults such as `0` and fields retained by `removeWhenHidden: false` can still cause errors. ([Altinn/app-lib-dotnet#1913](https://github.com/Altinn/app-lib-dotnet/issues/1913))
- After a rejected submit, validators with `NoIncrementalValidation` no longer run again after every save. Their errors stay until the next submit, with a text that says they are only checked again on submit. ([#21338](https://github.com/Altinn/altinn-studio/issues/21338))
- Checkboxes that create rows in a repeating group stay checked while another field in a row has a value the data model cannot store, such as a half-typed number. ([Altinn/app-frontend-react#4428](https://github.com/Altinn/app-frontend-react/issues/4428))
- Build checks accept comments in `config/applicationmetadata.json` and in a UI folder's `Settings.json`, as the app does. A comment gave the warning `ALTINNAPP0002` and stopped the other checks of the file. ([#22392](https://github.com/Altinn/altinn-studio/pull/22392))
- Workflow callbacks, notification condition checks and Nets payment webhooks no longer fail immediately after callback code rotation in apps with multiple replicas. ([#21872](https://github.com/Altinn/altinn-studio/issues/21872))
- Update localtest so service tasks, hooks and PDFs use the app owner's organization number from the CDN. They use Digdir's number for `ttd`, unknown owners or failed lookups. ([#22366](https://github.com/Altinn/altinn-studio/pull/22366))
- Signing no longer fails in a task with `uniqueFromSignaturesInDataTypes` when a signature data type it names has `actionRequiredToRead`. ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
- Archived data now matches the signature when a task signs its own data. Signing clears row IDs and applies configured hidden data removal even if validation blocks submission. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- After a lost response, retries skip the handler when the engine flags an unsettled attempt and Storage confirms the save. Retained step IDs prevent duplicate next steps. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177), [#22336](https://github.com/Altinn/altinn-studio/pull/22336))
- Workflow retries retain saved results when another attempt replaces or deletes files or models. Without a matching save, missing content triggers a retry and version conflicts fail permanently. ([#22339](https://github.com/Altinn/altinn-studio/pull/22339))
- During rolling deployments, replicas running preview.18 defer incompatible steps for up to a day by default. Older replicas can still reject unknown commands. ([#21866](https://github.com/Altinn/altinn-studio/issues/21866))
- With cached form data, a workflow no longer reports a failed event registration or instantiation notification just because the instance has changed or been deleted. ([#22553](https://github.com/Altinn/altinn-studio/pull/22553))

### Removed

- Breaking: Replace these removed `Altinn.App.Core` APIs ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
  - replace `DataModelWrapper` with `IFormDataWrapper` from `IInstanceDataAccessor.GetFormDataWrapper`
  - replace `await GetFrontendFeatures()` with `IFrontendFeatures.GetDictionary()`
  - use `lib**{creatorOrg}**{codeListId}**{version}` as the options ID instead of `AddAltinn3CodeList`
  - pass `Expression[]` instead of `List<Expression>` to `Expression`
  - pass `IInstanceDataMutator` instead of `Instance` to `UserActionContext`
- Breaking: Replace `IAppEvents` and `DefaultAppEvents` with `IOnProcessEndedHandler` for `OnEndAppEvent` logic, which v9 never called. Put blocking checks in validation or the last task's ending or abandoning hook. ([#21877](https://github.com/Altinn/altinn-studio/pull/21877))
- Breaking: Replace `IEmailNotificationClient`, `ISmsNotificationClient` and their models with `INotificationOrderClient`. `studioctl app upgrade v9` rewrites most uses and flags the rest. ([notifications documentation](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/notifications/), [Altinn/altinn-notifications#1483](https://github.com/Altinn/altinn-notifications/issues/1483))
- Breaking: Hidden rows marked for removal no longer leave `null` placeholders, so later rows move up. `studioctl app upgrade v9` removes `RowRemovalOption` from supported calls to `GetCleanAccessor`, `LayoutEvaluator.RemoveHiddenData`, `IFormDataWrapper.RemoveField` and `LayoutEvaluatorState.RemoveDataField`. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458))

## [9.0.0-preview.17] - 2026-12-03

### Added

- Repeating group rows show the highest severity as an icon linking to affected fields. Messages for fields editable in the table also appear below the row. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853), [#19946](https://github.com/Altinn/altinn-studio/issues/19946))
- `Authenticated.App.OnBehalfOf` tells code that runs in a process hook or service task who started the work: a user, a system user or a service owner. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))

### Changed

- Repeating group rows with errors keep their configured edit-button text. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853))
- Errors on a repeating group row's data object appear on the row and in the summary. Depending on validation settings, they can block saving the row or choosing **Next**. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853))
- Breaking: `IServiceTask` cannot reuse built-in task types, and `IProcessTask` cannot reuse built-in service task types. To avoid startup failure, update conflicting `Type` values in both custom implementations and `process.bpmn`. ([#20919](https://github.com/Altinn/altinn-studio/issues/20919))
- Breaking: Let active workflows finish before upgrading because the new version rejects their callbacks. If you’ve already upgraded, resume those workflows on the previous app version. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- Breaking: An app on this version runs locally only against an updated localtest. Run `studioctl env down` and `studioctl env up` to update it. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- Breaking: A Maskinporten token for an organization, without the service owner scope or a system user, cannot create instances or move the process, as it could in v8. Use a system user. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))

### Fixed

- The task error report now shows field errors missing both `dataElementId` and `componentId`. ([#22250](https://github.com/Altinn/altinn-studio/pull/22250))
- When Storage cannot serve the captured file version, a workflow step can read the current file only if its version ID matches. A different version causes a conflict and a missing file returns `404`. ([#22233](https://github.com/Altinn/altinn-studio/pull/22233))
- `UserProfile` prefill fills its fields again when a task starts, and when a process hook calls `IPrefill.PrefillDataModel`. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- The receipt page no longer stays blank with placeholder fields when every data type in the app, including the data model, has `autoDeleteOnProcessEnd`. It shows the receipt without attachments. ([#21999](https://github.com/Altinn/altinn-studio/pull/21999))

### Security

- Breaking: `process/next` now requires permission to complete the task, such as `write` or `sign`, even when callers specify `read` or a custom action. A configured `reject` action still requires only `reject`. ([#22220](https://github.com/Altinn/altinn-studio/pull/22220))

## [9.0.0-preview.16] - 2026-11-30

### Added

- `ALTINNAPP0704` flags unused methods named after an `IProcessTask` member they do not implement. ([ALTINNAPP0704](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0704/), [#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- A unit test that builds a `StageContext` can set its `ExecutionReferenceTime`. ([#22150](https://github.com/Altinn/altinn-studio/issues/22150))
- For subforms, `GET .../pdf/preview?dataElementId=` can infer `taskId` from a single matching PDF task. Supply `taskId` when several match to avoid `400`. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))

### Changed

- Breaking: Finish active service tasks before upgrading or later stages, including the final stage, can run twice. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Breaking: In `IServiceTask.DefineExecute`, compose `Stage` and `ExternalStage` calls on `PipelineBuilder.ServiceTask` and return `void`. Rerun `studioctl app upgrade v9` and check that `Stage` callbacks return `Task<ServiceTaskResult>` for service tasks and `Task<StageResult>` for lifecycle stages. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#egendefinerte-systemoppgaver-trenger-ny-form-og-nye-svarverdier), [#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Replace `pipeline.Finally(Execute)` with `pipeline.Stage(Execute)` and `ServiceTaskResult.Success()` with `ServiceTaskResult.Completed()` to continue normally. Use `ServiceTaskResult.EndTask(action)` to skip remaining stages and select the next flow. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Create results through `ServiceTaskResult`, `ServiceTaskReplyResult` or `StageResult` factories ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
  - store results as those base types
  - replace `SuccessfulServiceTaskResult` checks with `CompletedServiceTaskResult` or `EndedServiceTaskResult`
  - pattern-match failures to access the read-only `Kind` and `ErrorMessage` properties
- Breaking: Use `HandlerResult.Success()`, `FailedRetryable` or `FailedPermanent` in place of custom subclasses and `SuccessfulHandlerResult` or `FailedHandlerResult` constructors. Store results as `HandlerResult` and match `FailedHandlerResult` to read `Kind` and `ErrorMessage`. ([#22131](https://github.com/Altinn/altinn-studio/pull/22131))
- Breaking: Replace mailbox handles, `HandleReplies` and `ConcludeOnReplies` with `ExternalStage(send, onReply, timeout, onTimeout)`. Send with a `ReplyAddress` and return `ServiceTaskReplyResult` from reply handlers. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Set `ExternalStage` timeouts above zero and at most 21 days (seven by default) or startup fails. Without `onTimeout`, the step fails when the reply address closes before replies are handled. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: `DefineStart`, `DefineEnd` and `DefineAbandon` take a `PipelineBuilder.Lifecycle` and return `void`, and `Build()` is removed. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Rename the `mailboxId` named argument to `replyAddressId` in `IServiceTaskReplyForwarder.ForwardReply` calls. Replace `ServiceTaskReplyForwardException.MailboxId` with `ReplyAddressId` and `ServiceTaskReplyForwardOutcome.MailboxFull` with `TooManyReplies`. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Each service task stage now runs in a separate workflow. Studio’s admin panel and the workflow engine list the workflows after the first as “Service task stage”. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Fiks Arkiv tasks fail after a day without a receipt. Fiks IO retains the outgoing message for the same period. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))

### Fixed

- The app's OpenAPI description gives the `type` of a task's `userActions` as `ProcessAction` or `ServerAction`, as the app sends it, instead of a number. Regenerate clients built from it. ([#22168](https://github.com/Altinn/altinn-studio/pull/22168))
- Deleting a row in a repeating group deletes the attachments uploaded in that row and its nested rows, instead of leaving them in the instance. ([#22139](https://github.com/Altinn/altinn-studio/pull/22139))
- Deleting an attachment while the form is being saved no longer fails with an error message. ([#22139](https://github.com/Altinn/altinn-studio/pull/22139))
- Apps running against LocalTest no longer log `Not able to generate access token` on every call to Register, Profile and other platform services. ([#22165](https://github.com/Altinn/altinn-studio/pull/22165))
- PDFs of forms with large repeating groups are generated faster. A form with 936 rows of radio buttons and date pickers took 11 seconds to become a PDF, and now takes 5. ([#22148](https://github.com/Altinn/altinn-studio/pull/22148))
- Retrying a step that replaced or deleted a file no longer leaves transitions in `processing` when Storage retains the original version. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))
- Deploying a new stage after the current one no longer stalls running service tasks. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Resumed eFormidling shipments now fail if an attachment upload fails, preventing incomplete deliveries. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))
- After a `403` saving a process step, the callback retries and the app logs which service owner permissions to check in `config/authorization/policy.xml`. ([#21739](https://github.com/Altinn/altinn-studio/pull/21739))

### Removed

- Build checks `ALTINNAPP0702` and `ALTINNAPP0703` no longer apply. Use `ExternalStage` to pair send and reply handlers. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))

## [9.0.0-preview.15] - 2026-11-25

### Added

- Data processors, process hooks and service tasks can replace a form's whole data model with `await dataMutator.ReplaceFormData(element, model)`. The model is not copied: later reads and data processors get it, and changes to it are saved. ([#22029](https://github.com/Altinn/altinn-studio/pull/22029))
- `PlatformFrontendSettings:Development` set to `true` turns on the app frontend's developer tools, layout checks and error details, so set it only where developers test. Without it, TT02 and LocalTest still show them. ([#21860](https://github.com/Altinn/altinn-studio/pull/21860))
- Apps can confirm an instance as complete for the service owner when the process ends: set `"onProcessEnd": { "confirm": true }` in `applicationmetadata.json`. The app owner needs the `complete` action, which the app template's policy grants. ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- In `Development` and `Staging`, try published frontends with `?frontendVersion=9.0.0-preview.10` or “Frontend versjon” in developer tools where available. Production ignores the override. ([#21397](https://github.com/Altinn/altinn-studio/issues/21397))

### Changed

- Breaking: eFormidling and Fiks Arkiv no longer confirm instances themselves. Remove Fiks Arkiv's `successHandling.markInstanceComplete` and enable `onProcessEnd.confirm` in `applicationmetadata.json` only if all environments should confirm at process end. ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- Rejected Maskinporten credentials no longer prevent Fiks Arkiv apps from starting. The first request needing a token fails instead. ([#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- Breaking: Changing tasks leaves locks unchanged. Tasks listed in `taskIds` can write even to locked data, while `DataElement.Locked` controls writes if the list is absent or empty. ([#22099](https://github.com/Altinn/altinn-studio/pull/22099), [#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- Breaking: A process transition that has not passed its `LockTaskData` or `UnlockTaskData` step when the app is upgraded fails at that step, also when resumed. To finish it, resume it on the previous version. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- After a rollback to v8, data of tasks that ended under v9 is not locked, and v8 accepts changes to it from a later task's form unless `AppSettings:EnforceDataTypeTaskId` is on. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- `List` stacks columns on phones and tablets, including in read-only views and `Summary2`. Choose columns with `tableHeadersMobile` and use desktop view for sorting. ([#22000](https://github.com/Altinn/altinn-studio/pull/22000))

### Fixed

- Retrying a failed v8 service task via `process/next` or `process/resume` reruns its start hooks and the task. An allowed `reject` still abandons it. ([v9 upgrade guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/upgrade/), [#20991](https://github.com/Altinn/altinn-studio/issues/20991))
- Callbacks reaching v8 replicas during rollout now retry. After rollback, redeploy v9 before the step's retry budget expires (one day by default). ([#21866](https://github.com/Altinn/altinn-studio/issues/21866))
- eFormidling shipments no longer include data elements marked for deletion. ([#22060](https://github.com/Altinn/altinn-studio/pull/22060))
- Retrying a workflow request with different signed state or labels now preserves the original workflow's state. Changing the step payload or collection key still causes a conflict. ([#21609](https://github.com/Altinn/altinn-studio/pull/21609))
- Typing an invalid or unfinished date, such as `32.13.2026` or `12.12`, into a `Datepicker` bound to a `DateTime` field shows an invalid date message instead of crashing the form. ([Altinn/app-frontend-react#4180](https://github.com/Altinn/app-frontend-react/issues/4180))

### Removed

- Breaking: Replace `IProcessTaskDataLocker` with `taskIds` on the data type to control which tasks can change it. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))

## [9.0.0-preview.14] - 2026-11-20

### Changed

- Breaking: “Back to summary” and “Back to page” inherit “Next” validation. To skip return validation, set `validateOnBackToSummary` to `{ "page": "current", "show": [] }` at the same or a more specific level. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#returknapper-følger-valideringen-for-neste), [Altinn/app-frontend-react#1862](https://github.com/Altinn/app-frontend-react/issues/1862))
- Breaking: Clearing a non-nullable number or Boolean restores its initializer or defaults to `0` or `false`. Check initializers affected by hidden data removal or `IFormDataWrapper.Set`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Calculations match rows by `altinnRowId` with unique, nonempty GUIDs on every row. Omit all IDs for positional matching, as partial or duplicate IDs prevent updates. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Expressions read text with spaces around a number, such as `" 12 "`, as that number, in the form and on the server. A comma is still not a decimal separator, and the error now says so. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Breaking: Server expressions now reject Boolean strings such as `TRUE` and `True`. Use `true`, `false`, `1` or `0`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Calculations skip incompatible results, including lists containing `null` for non-nullable items. For `null` in non-nullable number or Boolean fields, the form keeps the value until the server restores the initializer or default on save. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- The form's `dataModel` expression fills missing schema-defined properties with `null` in objects and list rows. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))

### Fixed

- A calculation that gives a fraction, such as `0.3` from `["plus", 0.1, 0.2]`, is stored as `0.3` in a decimal field, not as `0.2999999999999999888977697537`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- A calculation that fails to evaluate on the server, such as `["if", "yes", 1]` on text that is not a boolean, no longer fails the save: the error is logged, the field keeps its value and the other calculations run. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Forms no longer keep saving and block navigation when a calculation returns `null`, for example after an input is cleared. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- A calculation for an item in a list at the top of the data model, such as `numbers[1]`, sets that item in the form. It made a separate field named `numbers[1]` before. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- A generated data model wrapper no longer writes through an item in a list of numbers or text when the path continues past it, such as `numbers[0].v`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Outside UTC, `Datepicker` now highlights the selected date and uses the correct default date range when `minDate` and `maxDate` are unset. ([#22012](https://github.com/Altinn/altinn-studio/pull/22012))

## [9.0.0-preview.13] - 2026-11-19

### Added

- Breaking: `ALTINNAPP1030` rejects `gatewayAction` on exclusive gateways immediately after `pdf`, `subformPdf` or `eFormidling` tasks, which return no action. If the preceding action determines the route, place the gateway before the service task. ([ALTINNAPP1030](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1030/), [#21997](https://github.com/Altinn/altinn-studio/pull/21997))
- Processors, hooks and service tasks can edit `Instance.DataValues` and `Instance.PresentationTexts` through `IInstanceDataMutator`. Changing keys derived from `dataFields` or `presentationFields` prevents saving. ([#22009](https://github.com/Altinn/altinn-studio/pull/22009))
- Calculations can set objects and lists. Objects retain unspecified properties, list rows match by position and keep `altinnRowId` unless the result supplies one, and shorter lists remove trailing rows. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928), [Altinn/app-lib-dotnet#1821](https://github.com/Altinn/app-lib-dotnet/pull/1821))
- New instances store calculated values before users open the form. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))

### Changed

- Breaking: `calculations` in `models/<dataType>.calculation.json` is now a list of `{"field": ..., "expression": ...}` items, run in list order. An app with a file in the old object format does not start; the message says to run `studioctl app upgrade v9`. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928), [Altinn/app-lib-dotnet#1821](https://github.com/Altinn/app-lib-dotnet/pull/1821))

### Fixed

- When targeting localtest, `UseMaskinportenAltinnAuthorization` and `IMaskinportenClient.GetAltinnExchangedToken` can obtain service owner tokens without Maskinporten credentials for requests specifying only scopes. ([#21962](https://github.com/Altinn/altinn-studio/pull/21962))

### Removed

- Breaking: Replace `IAppResources.GetCalculationConfiguration` with `GetCalculationConfig`, which returns `null` for a missing file but a configuration object for an empty list. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))

## [9.0.0-preview.12] - 2026-11-17

### Added

- Set `hideOptionalIndicator` to `true` in `Settings.json` to hide “Valgfritt” across the app or for a task. A component's `labelSettings.optionalIndicator` takes precedence. ([#21758](https://github.com/Altinn/altinn-studio/issues/21758))
- List tables can configure column widths using `tableColumns`. ([#21815](https://github.com/Altinn/altinn-studio/pull/21815))
- System users can use an app whose `policy.xml` requires authentication level 4 when the policy lowers the requirement for system users with the `urn:altinn:minimum-authenticationlevel-systemuser` obligation. ([Altinn/app-lib-dotnet#1855](https://github.com/Altinn/app-lib-dotnet/issues/1855))

### Changed

- Breaking: `ALTINNAPP0502` rejects `async void` methods, local functions and lambdas except event handlers taking `object` and `EventArgs` or a subclass. Return `Task` and await flagged calls. ([ALTINNAPP0502](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0502/), [#19788](https://github.com/Altinn/altinn-studio/issues/19788))
- Breaking: Explicit validation for `NavigationButtons`, `NavigationBar` and `CustomButton` actions configured in layouts takes precedence. Remove forward rules to inherit defaults, but keep backward rules to validate when going back. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#navigasjonskomponenter-bruker-egne-valideringsinnstillinger), [#21845](https://github.com/Altinn/altinn-studio/pull/21845), [#21848](https://github.com/Altinn/altinn-studio/pull/21848))
- Breaking: Inherited `init`-only properties or recursion through base classes can force all models to use reflection. Change the model or, under `TreatWarningsAsErrors`, add `CS8785` and `AD0001` to `WarningsNotAsErrors`. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- Breaking: New apps require a stable .NET 11 SDK starting at 11.0.100. ([#21863](https://github.com/Altinn/altinn-studio/pull/21863))

### Fixed

- Attachments in `AttachmentList` no longer show as plain text until the page is reloaded after the user changes a field or a `CustomButton` runs a server action. Files the action adds, such as a generated PDF, can be opened too. ([#17706](https://github.com/Altinn/altinn-studio/issues/17706))
- Backend expressions can now read inherited properties on derived data model classes. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- Self-referencing models and `init`-only properties now disable wrapper generation with warnings instead of causing compiler crashes or generated code errors. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- A field's custom `errorMessage` from the data model's JSON schema is shown for schema validation errors when its definition is reached through a nested `$ref`, instead of the standard message. ([Altinn/app-frontend-react#4389](https://github.com/Altinn/app-frontend-react/issues/4389))
- Uploading a `.7z` file that Windows reports as `application/x-compressed` no longer fails with a content type mismatch when the data type allows `application/x-compressed`. ([Altinn/app-lib-dotnet#1905](https://github.com/Altinn/app-lib-dotnet/pull/1905))
- `copyInstanceSettings.includeAttachments` no longer fails on indexers or read-only properties. Copying skips indexers, preserves read-only strings and updates attachment IDs in nested lists. ([Altinn/app-lib-dotnet#1895](https://github.com/Altinn/app-lib-dotnet/pull/1895))
- App JSON files containing comments or trailing commas no longer cause startup, expression evaluation, or resource loading to fail. ([#21846](https://github.com/Altinn/altinn-studio/pull/21846))
- `Settings.json` now honors ([#21825](https://github.com/Altinn/altinn-studio/pull/21825))
  - `navigationTitle`, `hideAppNameInPdf` and `validationOnNavigation` on individual tasks
  - `expandedByDefault: true` even on inactive navigation groups
  - `show: ["Invalid"]` for navigation validation at app and task level
- List tables with many text cells render faster, including read-only tables. ([#21814](https://github.com/Altinn/altinn-studio/pull/21814))
- Forms with many Datepicker components render and respond faster while their calendars are closed. ([#21813](https://github.com/Altinn/altinn-studio/pull/21813))
- Signing notifications use registered details only for channels missing `MobileNumber` or `EmailAddress` in `CommunicationConfig.Notification`. Service owners pay for SMS sent to registered numbers. ([#21391](https://github.com/Altinn/altinn-studio/pull/21391))
- When a signing task ends, organizations represented by signees lose that task's delegated read, sign and `AdditionalActionsToDelegate` rights. Earlier completed tasks are unaffected. ([#21399](https://github.com/Altinn/altinn-studio/pull/21399))

## [9.0.0-preview.10] - 2026-11-09

### Added

- Breaking: Supply `WorkflowId` and `StepId` as `Guid` values when constructing process hook contexts. Use `StepId` as a stable idempotency key across retries, adding a distinct, stable name per call for multiple external calls. ([#21715](https://github.com/Altinn/altinn-studio/pull/21715))

### Changed

- Breaking: The data patch API no longer exposes JsonPatch.Net ([#21762](https://github.com/Altinn/altinn-studio/pull/21762))
  - use `JsonPatchOperation.ParseList` for `DataPatchRequest.Patch` and `PatchListItem.Patch`
  - remove `InternalPatchService` from controller constructors
  - remove references to the internal `DataPatchResult`
- Breaking: Avoid `move`, `copy` and paths starting with `#` in data patches to prevent `400` responses. Update checks for the `detail` text of failed `test` operations. ([#21762](https://github.com/Altinn/altinn-studio/pull/21762))
- The app saves the new task before running its start hooks and stages. If startup fails, the instance stays on that task and you can retry with `process/resume`. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- Breaking: Finish active transitions before upgrading. Pending `MutateProcessState` steps will fail. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- `process/next` and `process/resume` answer `202 Accepted` when a start stage of the task being entered defers, as they do for a deferring service task, instead of holding the request until the stage completes. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- Apps use the font Inter instead of Altinn-DIN, like Designsystemet, also in PDFs. Inter is wider, so check that labels and values in narrow columns still fit. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))
- Build check `ALTINNAPP1017` reports each `taskIds` entry that names no task. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Breaking: a data type in `applicationmetadata.json` is bound to tasks with `taskIds`, so it can belong to several tasks; `taskId` is no longer read. `studioctl app upgrade v9` rewrites it, and build checks `ALTINNAPP0603` and `ALTINNAPP0604` report any that remain. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Breaking: For task-bound data types, list every writing task in `taskIds`, including writes through hooks, service tasks and `IDataClient`. After process end, Storage permits only `autoDeleteOnProcessEnd` deletions. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Forms are about 100px wider on screens 1200px and wider, so fields have more room and labels wrap less. A form also no longer gets narrower as the window is widened past 1200px. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))

### Fixed

- Fixed a loading screen that could stay visible after a task transition finished if the destination task opened while the transition was still in progress. ([#21696](https://github.com/Altinn/altinn-studio/pull/21696))
- Switching submissions or languages refreshes payment and order details. Payment information also refreshes on task changes and after successful payments without an external redirect. ([#21683](https://github.com/Altinn/altinn-studio/pull/21683))
- The app's OpenAPI document at `/{org}/{app}/v1/customOpenapi.json` no longer fails with a server error when a data type, such as `ref-data-as-pdf`, is not bound to a task. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Read-only fields that are required, such as calculated sums, no longer show the "Må fylles ut" tag, since the user cannot fill them in. ([#21565](https://github.com/Altinn/altinn-studio/issues/21565))

### Removed

- Breaking: Replace `GET .../data/{dataGuid}/validate` with `GET .../instances/{instanceOwnerPartyId}/{instanceGuid}/validate`, which validates only the current task. For one element, filter the returned issues by `dataElementId`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#vi-har-fjernet-datadataguidvalidate), [#21783](https://github.com/Altinn/altinn-studio/pull/21783))
- Breaking: Drop `IAppMetadata` from `ValidateController` constructor calls and remove checks for `DataElementValidatedAtWrongTask` and `Altinn.App.Core.Models.Validation.ValidationException`. ([#21783](https://github.com/Altinn/altinn-studio/pull/21783))
- Breaking: Task bindings always apply when `taskIds` is nonempty. Check the listed tasks and run `studioctl app upgrade v9` to remove `AppSettings.EnforceDataTypeTaskId`. ([#21464](https://github.com/Altinn/altinn-studio/pull/21464))

## [9.0.0-preview.9] - 2026-10-28

### Added

- Studio's admin panel names steps after methods, as in “Store receipt” for `StoreReceipt`. Lambdas and a service task's own `Execute` provide no name. ([#21580](https://github.com/Altinn/altinn-studio/pull/21580))
- `workflow.firstFailedAt` shows when the current step's consecutive failures began. ([#21380](https://github.com/Altinn/altinn-studio/issues/21380))
- PDF preview in the app developer tools can now show a PDF or subform PDF service task before the instance reaches it, including individual subforms. `GET .../pdf/preview` accepts optional `taskId` and `language`; subform PDF service tasks require `dataElementId`. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- `GET .../pdf/preview` now appears in the app's OpenAPI documentation for integrations that use the API directly. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Match the data types in `process.bpmn` to those in `applicationmetadata.json` ([#21024](https://github.com/Altinn/altinn-studio/pull/21024))
  - `ALTINNAPP1013`–`ALTINNAPP1015` block builds for missing or incompatible types
  - `ALTINNAPP1016`–`ALTINNAPP1019` warn about ownership, unknown tasks and ignored IDs
- Breaking: Check task settings in `process.bpmn` ([#21025](https://github.com/Altinn/altinn-studio/pull/21025))
  - `ALTINNAPP1020` blocks builds for missing or invalid required settings
  - `ALTINNAPP1021` and `ALTINNAPP1022` warn about misspelled elements and unsupported `env` attributes
- Breaking: Build checks `ALTINNAPP1004`–`ALTINNAPP1012` and `ALTINNAPP1023` reject invalid flows in `process.bpmn`, such as missing targets and conditions on default flows. Gateway loops and unlisted gateway defaults produce warnings. ([#21023](https://github.com/Altinn/altinn-studio/pull/21023), [#21105](https://github.com/Altinn/altinn-studio/pull/21105))
- Set `ValidationIssue.ComponentId`, `DataElementId` and `RowIndexes` (outermost first) to target a repeating group row without a `Field`. Required-field errors appear only on the relevant component. ([#21286](https://github.com/Altinn/altinn-studio/pull/21286))
- Breaking: Builds fail with `ALTINNAPP0902` when `autoDeleteOnProcessEnd` is true and `preventInstanceDeletionForDays` is positive. Disable automatic deletion or remove the retention period in `applicationmetadata.json`. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- `IOnProcessEndedHandler` can read or change instance data after process end, before `autoDeleteOnProcessEnd` runs. Make the handler idempotent because it may retry. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- In `copyInstanceSettings`, select what to copy with `includeDueBefore`, `includedDataValues` and `includedPresentationTexts`. `copy.sourceInstanceId` identifies the immediate source unless `includedDataValues` preserves its existing value. ([#20862](https://github.com/Altinn/altinn-studio/issues/20862), [Altinn/app-lib-dotnet#1882](https://github.com/Altinn/app-lib-dotnet/pull/1882))
- Custom `IProcessTask` implementations can split startup, completion and abandonment into stages that save and retry independently. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))

### Changed

- The signing task ends in two stages: it revokes the signees' delegated rights, then stores the signing PDF, so the PDF is never readable on rights the task gave, and a retried PDF stage does not revoke again. ([#21568](https://github.com/Altinn/altinn-studio/pull/21568))
- Breaking: Update service task pipelines ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
  - replace `IPipelineServiceTask` with `IServiceTask` and `Define` with `DefineExecute`
  - for single operations, call `pipeline.Finally(Execute)`
  - replace `IServiceTask.StepOptions` with timeout, retry and wait settings on individual steps
- Users can browse read-only pages from `pages.order` in `ui/<taskId>` during service tasks, including waits and retries. They cannot edit, submit or run server actions. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#systemoppgaver-viser-sidene-i-ui-mappen-mens-de-kjører), [#21361](https://github.com/Altinn/altinn-studio/issues/21361), [#21362](https://github.com/Altinn/altinn-studio/issues/21362))
- Service task pages warn when a step fails twice consecutively or remains unsuccessful 20 seconds after its first failure. ([#21380](https://github.com/Altinn/altinn-studio/issues/21380))
- Breaking: `pages.order` controls on-screen pages. PDF tasks require one of the following at build and startup ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-har-fått-sitt-eget-steg-i-prosessen), [#21361](https://github.com/Altinn/altinn-studio/issues/21361))
  - `pages.pdfLayoutName` in `Settings.json` naming an existing layout (`ALTINNAPP1026`), or
  - a nonblank `autoPdfTaskIds` entry in `process.bpmn` (`ALTINNAPP1000`). `ALTINNAPP1002` warns about self-references and extra blanks
- Grid shows all the text in its cells instead of cutting it off with an ellipsis after two lines. `textOverflow` on Grid cells is deprecated: it has no effect, and you can remove it from your layouts. ([#21379](https://github.com/Altinn/altinn-studio/pull/21379))
- `GET .../pdf/preview` now allows 20 previews per minute across all instances by default; further requests return 429 with `Retry-After`. Configure `PdfGeneratorSettings:PreviewRateLimit` using `PermitLimit` (0 disables the limit), `Window` and `QueueLimit` (requests queued for the next window). ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: `IPdfService.GeneratePdf` and `IPdfGeneratorClient.GeneratePdf` now return `Task<byte[]>` ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
  - use the bytes directly or wrap them in a `MemoryStream`
  - for `IPdfService`, pass a language and name the `isPreview` and cancellation token arguments
  - implement `GenerateSubformPdf` in custom services
- Breaking: To avoid build error `ALTINNAPP1024` and startup failure, set `subformUiFolder` in `<altinn:subformPdfConfig>` to the subform's own UI folder, separate from task folders. Declare the folder's `defaultDataType` in `applicationmetadata.json`. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: Use `subformUiFolder` in `subformPdf` tasks and PDF metadata. `studioctl app upgrade v9` replaces `subformComponentId` and `subformDataTypeId` in task configurations, where they now cause build error `ALTINNAPP0602`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-av-underskjema-bruker-ui-mappen-til-underskjemaet), [#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: the `PdfController` constructor takes an `IAppResources`. Pass one if your code creates or extends the controller. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: `SubformPdfContext.ComponentId` is replaced by `UiFolder`. A custom `IPdfService` must render a subform entry at the task's URL with the `subformUiFolder` and `subformDataElementId` query parameters, instead of under the Subform component's path. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- End users with `write` can now retry a failed service task that your app registers itself, such as your own `IServiceTask`. They previously needed an action named after the task type, which your policy no longer needs to grant. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- Build check `ALTINNAPP0800` no longer requires task-specific grants such as `confirm` or `reject` for the app owner. Keep `read` and `write`, plus `complete` for eFormidling or Fiks Arkiv and `delete` for `autoDeleteOnProcessEnd`. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- Breaking: Keep one handler per task for each start, end or abandonment hook and one `IOnProcessEndedHandler` per app. Duplicates fail at startup or, for hooks requiring request state, at execution. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Breaking: To avoid startup failure, include `application/xml` in `allowedContentTypes` for Fiks Arkiv archive and confirmation records or leave the list empty. ([#21415](https://github.com/Altinn/altinn-studio/pull/21415))
- With `RemoveHiddenData` enabled, data annotations validate after hidden values are cleared. Required fields and non-nullable fields reset to defaults can still fail. ([Altinn/app-lib-dotnet#1865](https://github.com/Altinn/app-lib-dotnet/issues/1865))
- XSD validation messages include the invalid field's XML path, such as `/Skjema/melding/gruppe[2]/felt`, or `/` if unknown. ([Altinn/app-lib-dotnet#1859](https://github.com/Altinn/app-lib-dotnet/pull/1859))
- When a copy validator rejects copying an instance from the inbox, the user sees a page with the message instead of JSON. ([Altinn/app-lib-dotnet#1869](https://github.com/Altinn/app-lib-dotnet/pull/1869))
- Breaking: Forms translate built-in messages but display `ValidationIssue.Description` literally ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
  - use `CustomTextKey` for text resources
  - `studioctl app upgrade v9` moves recognized keys and migrates overrides like `DataElementTooLarge` and `pdfPreviewText` to `validation_errors.*` and `pdf.*`
- Breaking: Identify API validation issues by `code`. The API translates `description` for built-in issues with translated keys, but direct uploads can still return `DataElementTooLarge` in English. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- Breaking: Handle data API errors ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
  - obsolete `POST .../data?dataType=` returns a validation list (`400`) or problem details (`409`, `413`)
  - `GET`, `PUT` and `DELETE` return `400` problem details if the URL misidentifies the element's data type
  - `studioctl app upgrade v9` removes `JsonObjectInDataResponse`
- Breaking: Handle attachment `PUT` errors ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
  - validation failures, including missing `Content-Disposition` or excessive `Content-Length`, return `400` with `uploadValidationIssues` in `DataPostErrorResponse`
  - oversized bodies detected while reading return `413` with `ProblemDetails`
- Breaking: Remove the `IFrontendFeatures` argument when constructing or extending `DataController`. ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
- When service tasks defer or await replies, `PUT .../process/next` and `POST .../process/resume` return `202 Accepted`. While `workflow.status` is `processing`, poll `GET .../process` because repeating `process/next` returns `409 Conflict`. Investigate `failed` transitions before resuming. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#systemer-som-bruker-api-et-til-appen-får-nye-svar), [#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Breaking: `PUT .../process/next` waits for matching submissions against the same instance version but can return `409` with `retrying` once processing starts. Refresh before retrying `409` responses with `processNextState` set to `instanceChanged` or `concurrentTransition`. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: In `IProcessExclusiveGateway` calls during `PUT .../process/next`, `IDataClient` runs as the caller, while gateways after service tasks run in callbacks. To read as the app, use the `IInstanceDataAccessor` passed to `Filter`. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: `PUT .../process/next` records `Process.GenerateChangeEvent` and `Process.End` in the request trace before committing the transition. Do not count `Process.End` spans as completed processes. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: Exclusive gateways check flows at startup ([#21105](https://github.com/Altinn/altinn-studio/pull/21105))
  - remove conditions from the default, taken only when no other flow matches
  - add missing conditions or designate a default unless only one flow exists or `IProcessExclusiveGateway` chooses
- Long text in Paragraph, Alert and Panel components and in field descriptions now wraps at about 70 characters per line, so it is easier to read on wide screens. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))
- Breaking: Update process hook and service task types ([#21554](https://github.com/Altinn/altinn-studio/pull/21554))
  - `HandlerResult` replaces `HookResult`, with `SuccessfulHandlerResult` and `FailedHandlerResult`
  - `IOnTaskAbandoningHandler` replaces `IOnTaskAbandonHandler` and takes `OnTaskAbandoningContext`
  - `SuccessfulServiceTaskResult`, `FailedServiceTaskResult` and `DeferredServiceTaskResult` replace `ServiceTaskSuccessResult`, `ServiceTaskFailedResult` and `ServiceTaskDeferredResult`
- Breaking: Rename `ServiceTaskContext`, `ServiceTaskAttempt` and `ServiceTaskWait` to `StageContext`, `StageAttempt` and `StageWait`. Drop the `ServiceTask` prefix from `ServiceTaskStageResult`, `ServiceTaskStageExchangeResult` and `ServiceTaskStageAwaitNextReplyResult`. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
- Breaking: Replace `ServiceTaskPipelineBuilder` with `PipelineBuilder` ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
  - end service task pipelines with `Finally` or `ConcludeOnReplies`
  - end task lifecycle pipelines with `Build()` and do not open mailboxes in them

### Fixed

- A PDF service task whose UI folder lists no page in `order` no longer times out while generating its PDF. ([#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Retrying the end of a payment task no longer stores a duplicate receipt. ([#21560](https://github.com/Altinn/altinn-studio/pull/21560))
- Scheduled instantiation notifications stop when the callback finds the instance deleted or missing. ([Altinn/app-lib-dotnet#1864](https://github.com/Altinn/app-lib-dotnet/issues/1864))
- Apps exporting OpenTelemetry directly to Application Insights now disable trace sampling and trace-based log sampling by default. ([Altinn/app-lib-dotnet#1889](https://github.com/Altinn/app-lib-dotnet/pull/1889))
- Submitting no longer fails when a hidden Map component has drawn geometries and `RemoveHiddenData` is enabled. ([Altinn/app-lib-dotnet#1862](https://github.com/Altinn/app-lib-dotnet/issues/1862))
- Copying an instance with `copyInstanceSettings.includeAttachments`:
  - keeps the tags on its attachments ([Altinn/app-lib-dotnet#1888](https://github.com/Altinn/app-lib-dotnet/pull/1888))
  - shows the attachments of a `FileUpload` in a repeating group in the copy ([Altinn/app-lib-dotnet#1894](https://github.com/Altinn/app-lib-dotnet/pull/1894))
- OpenAPI omits `dataGuid` for data creation and lists `instanceOwnerPartyId` as an optional integer query parameter for instance creation. ([Altinn/app-lib-dotnet#1863](https://github.com/Altinn/app-lib-dotnet/issues/1863))
- Validation messages with texts from the app backend, such as XSD errors, now show as text in the form instead of a raw key like `backend.xsd_validation`. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- File validation errors during upload are now in the user's language. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- OpenAPI now documents data API errors and `200` for `POST .../data/type/{dataType}`. The obsolete `POST .../data?dataType=` still returns `201`. ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
- If `PUT .../process/next` cannot determine the next task, it returns `500` and stays on the current task. Check whether `IUserAction` already saved instance data before retrying. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Apps whose `presentationFields` or `dataFields` in `applicationmetadata.json` point at empty form fields no longer save the instance to Storage on every process step when nothing changed. `DataHelper.GetUpdatedDataValues` no longer returns empty values for keys the instance does not have. ([#21285](https://github.com/Altinn/altinn-studio/pull/21285))
- Apps owned by `ttd` now act as `ttd`, not `digdir`, when they call Altinn as the service owner, so the `[org]` rules in `policy.xml` apply to them. A separate rule for `digdir` is no longer needed. ([#21474](https://github.com/Altinn/altinn-studio/pull/21474))
- The app's OpenAPI documentation for `PUT .../process/next` now describes the response it returns, including `processTasks`, `workflow` and the actions on `currentTask`, instead of a top-level `actions` that never appears. ([#21553](https://github.com/Altinn/altinn-studio/pull/21553))
- Delegated signing retries the step that failed when Access Management, Correspondence or Register is briefly unavailable, instead of leaving signees without signing rights or a notification. A retry does not notify anyone twice. ([#21182](https://github.com/Altinn/altinn-studio/pull/21182))

### Removed

- Breaking: Replace `IProcessTask.Start`, `End` and `Abandon` with `DefineStart`, `DefineEnd` and `DefineAbandon`. Register work with `PipelineBuilder.Stage` using methods that take `StageContext` instead of `ProcessTaskContext` and return `Task<StageResult>`. ([#21582](https://github.com/Altinn/altinn-studio/pull/21582))
- Breaking: Replace `IPdfService.GenerateAndStorePdf` with `GeneratePdf` and `IInstanceDataMutator.AddBinaryDataElement`. Use `ref-data-as-pdf` and `generatedFromTask` to preserve cleanup when the task restarts. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: the `PdfService.GenerateAndStorePdf` trace span is removed. Update queries, dashboards and alerts to use `PdfService.GeneratePdf` for PDF service tasks. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Move `IOnProcessEndingHandler` and `IProcessEnd` logic to `IOnProcessEndedHandler`. Put blocking checks in the last task's `IOnTaskEndingHandler`, or in `IOnTaskAbandoningHandler` when rejection ends the process. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#iprocessend-er-erstattet-av-ionprocessendedhandler), [#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Breaking: Replace checks for `WorkflowFailureKind.AcquireConflict` or `acquireConflict` with `processNextState: "instanceChanged"` in `PUT .../process/next` responses. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: `Altinn.App.Api.Models.AppProcessState` is removed. Use `Altinn.App.Core.Internal.Process.Elements.AppProcessState`, which the process endpoints return. ([#21553](https://github.com/Altinn/altinn-studio/pull/21553))
- Breaking: `PUT .../process/completeProcess` is removed. Call `PUT .../process/next` instead, for example to end a feedback task once your system has processed the submission. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#vi-har-fjernet-processcompleteprocess), [#21562](https://github.com/Altinn/altinn-studio/pull/21562))

## [9.0.0-preview.8] - 2026-10-14

### Changed

- Breaking: Update your SDK and runtime for .NET 11 RC2 and retarget the app to `net11.0`. `studioctl app upgrade v9` retargets supported projects. ([#21108](https://github.com/Altinn/altinn-studio/pull/21108))
- Breaking: Update the workflow engine first or `Wait.IsFinalCheck` always returns `false`. ([#20999](https://github.com/Altinn/altinn-studio/pull/20999))
- Breaking: Several app library methods dropped the `Async` suffix. `studioctl app upgrade v9` renames supported calls and implementations, including `IAppOptionsProvider.GetAppOptions` and `IDataListProvider.GetDataList`, and flags unresolved calls for review. ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))

### Fixed

- Waiting service tasks can report their own error on the final check, but deferring again returns `wait_expired`. Set `Wait.IsFinalCheck` explicitly in tests. ([#20999](https://github.com/Altinn/altinn-studio/pull/20999))
- PDF tasks using `autoPdfTaskIds` now omit pages and components listed in `excludeFromPdf` in each task's `Settings.json`. ([#21107](https://github.com/Altinn/altinn-studio/issues/21107))

### Removed

- Breaking: Replace `IPdfFormatter` and `pdf/format` with `excludeFromPdf` in the task's `Settings.json` or a custom PDF layout for conditional exclusions. `studioctl app upgrade v9` removes unused formatters and flags the rest. ([#19785](https://github.com/Altinn/altinn-studio/issues/19785))
- Breaking: Replace two-argument `LayoutEvaluator.RemoveHiddenDataAsync` and synchronous `RemoveHiddenData` with `await LayoutEvaluator.RemoveHiddenData(state, rowRemovalOption, evaluateRemoveWhenHidden: false)`. `studioctl app upgrade v9` rewrites asynchronous calls it can resolve and flags synchronous calls for manual migration. ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))
- Breaking: Replace three-argument `IProcessExclusiveGateway.FilterAsync` with `Filter(outgoingFlows, instance, dataAccessor, processGatewayInformation)`. `studioctl app upgrade v9` updates supported implementations, but you must add `dataAccessor` to calls and overridable methods. ([#19782](https://github.com/Altinn/altinn-studio/issues/19782))

## [9.0.0-preview.7] - 2026-10-07

### Added

- While processing, `workflow.failedAttempts` counts consecutive failures of the current step scheduled for retry. `workflow.resumedAt` records the latest resume, and users see warnings for repeated failures. ([#20670](https://github.com/Altinn/altinn-studio/pull/20670))
- `StartupHelper.GetApplicationId(contentRootPath)` lets Swagger and telemetry identify apps launched outside their content root. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Custom process tasks can validate their configuration at app startup by implementing `IProcessTask.ValidateConfiguration`. The hook receives the BPMN task id, hosting environment and application metadata. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Startup warns about registered service tasks outside `Altinn.App.Core` that `process.bpmn` never uses. ([#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- Breaking: Build error `ALTINNAPP1003` flags incorrect BPMN elements for built-in tasks and custom tasks with a constant `Type`. Use `<bpmn:serviceTask>` for service tasks and `<bpmn:task>` for other tasks. ([ALTINNAPP1003](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1003/), [#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- PDF checks `ALTINNAPP1000` through `ALTINNAPP1002` now also run for `pdf` tasks incorrectly declared as `<bpmn:task>`. ([#20352](https://github.com/Altinn/altinn-studio/issues/20352))

### Changed

- Breaking: Invalid signing or payment settings prevent startup. For delegated signing, register exactly one matching signee provider and configure a correspondence resource for staging and production, either shared or environment-specific. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Breaking: Startup fails if `process.bpmn` is unreadable or a task has a blank or unknown `<altinn:taskType>` or the wrong BPMN element. Match the registered type exactly, including case. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832), [#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- Breaking: For service tasks with the same interface and type, the last registration now runs. Remove duplicates or register the intended implementation last. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Breaking: `DataType.EnablePdfCreation` changed from `bool` to `bool?` and is obsolete. Remove C# references and use PDF service tasks, which `studioctl app upgrade v9` creates from supported `enablePdfCreation` metadata. ([#19667](https://github.com/Altinn/altinn-studio/issues/19667))
- Breaking: App files resolve from the host's content root ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
  - fix invalid JSON in loaded `config/`, `models/`, `options/` and `ui/` resources and restore missing `config/applicationmetadata.json` to avoid startup failure
  - use case-sensitive resource IDs such as `ServiceModel` for `models/ServiceModel.schema.json`
- In `Development`, valid resource edits take effect without restarting. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Replace `EnabledFor` filters with `true` or `false` under `FeatureManagement` or startup fails. For `IFeatureManager`, add `Microsoft.FeatureManagement.AspNetCore` and call `AddFeatureManagement()`, or switch to `IFrontendFeatures.IsEnabled`. ([#20744](https://github.com/Altinn/altinn-studio/pull/20744))
- Breaking: Implement `IFrontendFeatures.GetDictionary()` in custom providers and use it in place of the obsolete `GetFrontendFeatures()`. ([#20744](https://github.com/Altinn/altinn-studio/pull/20744))
- Breaking: Only named arguments to `IAppResources.GetModelJsonSchema`, `GetPrefillJson` and `GetXsdSchema` change. `studioctl app upgrade v9` renames `modelId:` and `dataModelName:` to `dataTypeId:`. ([#20745](https://github.com/Altinn/altinn-studio/pull/20745))
- Breaking: App service classes such as `DataClient` and `Altinn.App.Core.Internal.Language.ApplicationLanguage` are now internal. Inject their interfaces (`IDataClient` and `IApplicationLanguage`) and review other references flagged by `studioctl app upgrade v9`. ([#20746](https://github.com/Altinn/altinn-studio/pull/20746), [#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Implement or mock the new `IAppMetadata` properties `ApplicationMetadata`, `XacmlPolicy` and `ProcessDefinition`, treating shared metadata as read-only. `studioctl app upgrade v9` rewrites awaited calls to the obsolete getters. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Remove `ApplicationMetadata.Client.*` and `ApplicationMetadata.Service.*` span filters from dashboards and queries. The app no longer traces these reads. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: `AppSettings.RequiredValidation`, `ExpressionValidation` and `RemoveHiddenData` now default to `true`. Apps that are not ready can set each key to `false` under `AppSettings` in `appsettings.json`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#v9-sletter-data-i-skjulte-felt-som-standard), [#18684](https://github.com/Altinn/altinn-studio/issues/18684))
- Breaking: `IEventsClient.AddEvent` takes an optional `idempotencyKey` ahead of its cancellation token. An app passing the cancellation token positionally must pass it by name (`cancellationToken:`). ([#20584](https://github.com/Altinn/altinn-studio/pull/20584))
- The workflow that marks an instance as processing at the start of a process next is named `Process next: Mark instance as processing` instead of `Process next: acquire`. ([#20848](https://github.com/Altinn/altinn-studio/pull/20848))
- Parties accessible only through delegated instances disappear from party selection, but users can still open the instances directly. Update localtest for local runs. ([#20637](https://github.com/Altinn/altinn-studio/issues/20637))
- Breaking: `GetPartyList` and `ValidateSelectedParty` on `IAuthorizationClient` and `IAuthorizationService` no longer take a `userId`, and always use the authenticated user. Remove the argument from your calls. ([#20637](https://github.com/Altinn/altinn-studio/issues/20637))

### Fixed

- The app reads both spellings, but the schema flags `allowedContributers`. `studioctl app upgrade v9` renames it to `allowedContributors` unless both keys exist on a data type, in which case keep only `allowedContributors` with the intended list. ([#20846](https://github.com/Altinn/altinn-studio/pull/20846))
- An eFormidling task whose `<altinn:disabled>` is neither `true` nor `false` now stops startup with an error naming the field and the environment, instead of an unexplained parse failure. Leaving it out or blank still enables eFormidling. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Retrying a workflow step no longer duplicates instance creation, task change or process completion events. ([#20584](https://github.com/Altinn/altinn-studio/pull/20584))
- PDFs now use the language selected in the app. Service tasks, process hooks and gateways also receive it through `IInstanceDataAccessor.Language`. ([#20910](https://github.com/Altinn/altinn-studio/pull/20910))
- Creating an instance no longer fails with an internal server error when the start event leads straight to an exclusive gateway with conditions. ([#20910](https://github.com/Altinn/altinn-studio/pull/20910))

### Removed

- Breaking: Delete `AppSettings.BaseResourceFolderContainer` and `AppSettings.DefaultBootstrapUrl` from app configuration and code. ([#18684](https://github.com/Altinn/altinn-studio/issues/18684))
- Breaking: Remove `AppSettings.AppBasePath`, custom paths such as `UiFolder` and related constants such as `JSON_SCHEMA_FILENAME`. Use the folder structure Studio creates under the host's content root. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: remove the `POST .../process/start` endpoint. Instances are created with their process already started, so create them through the app's instantiation endpoints instead of starting a process on an instance created outside the app. ([#20903](https://github.com/Altinn/altinn-studio/pull/20903))

### Security

- Breaking: Let active transitions finish before upgrading. The app rejects older callbacks whose tokens lack the required command or actor information. ([#20791](https://github.com/Altinn/altinn-studio/issues/20791))

## [9.0.0-preview.6] - 2026-09-18

### Added

- Breaking: Fix build errors in `presentationFields` and `dataFields` in `applicationmetadata.json` ([ALTINNAPP0900](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0900/), [ALTINNAPP0901](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0901/), [#20351](https://github.com/Altinn/altinn-studio/pull/20351))
  - `ALTINNAPP0900` requires unique IDs per collection and data type
  - `ALTINNAPP0901` rejects references to undeclared data types
- Fiks Arkiv supports ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))
  - ordered case file classifications in `metadata.caseFileClassifications`, including the instance owner
  - an administrative unit in `metadata.caseFileAdministrativeUnit`
  - document `format` and `variant` codes with optional descriptions

### Changed

- Breaking: `AppSettings.EnforceDataTypeTaskId` defaults to `true`. If writes outside the bound task return `409`, correct the binding or temporarily set the flag to `false`. ([#20474](https://github.com/Altinn/altinn-studio/pull/20474))
- Fiks Arkiv now declares `arkivmelding.xml` and XML attachments as `text/xml`. Check that the receiving archive accepts this media type. ([#20443](https://github.com/Altinn/altinn-studio/pull/20443))
- A `process/next` request starts one workflow to claim the instance and another to advance the process. ([#20407](https://github.com/Altinn/altinn-studio/pull/20407))
- Breaking: Replace `Instance` with `IInstanceDataAccessor` in `IProcessNavigator.GetNextTask` calls and implementations. Drop `IServiceProvider` from `ProcessNavigator` constructor calls. ([#20407](https://github.com/Altinn/altinn-studio/pull/20407))
- Breaking: Deployed apps require the Maskinporten client provisioned by Studio at startup. Remove `MaskinportenSettingsFilepath`, `AppSettings.RuntimeSecretsDirectory` and the built-in client's `MaskinportenSettings`, keeping any section used by `Altinn.ApiClients.Maskinporten`. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Local apps can start without Maskinporten credentials. Supply them with `studioctl app maskinporten set` without restarting. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: Remove `AppCodes` settings and update `studioctl` before running locally. Apps now require platform-provided callback codes at startup. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: the `Maskinporten.GetAccessToken` and `Maskinporten.GetAltinnExchangedAccessToken` traces no longer carry the `maskinporten.variant` attribute. Repoint any dashboard or query that groups or filters on it. ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
- Breaking: After a permanent workflow failure, `process/next` returns `409 Conflict` with `resumeRequired` for every action, including `reject`. Call `POST .../process/resume` for `resumeRequired` and wait for automatic retries if the state is `retrying`. ([#20326](https://github.com/Altinn/altinn-studio/pull/20326))
- Breaking: Fiks Arkiv advances even with `moveToNextTask: false` ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
  - startup requires an exclusive gateway with at least two outgoing flows immediately after each Fiks Arkiv task
  - `studioctl app upgrade v9` removes `moveToNextTask` where possible and flags missing gateways
- Route `successHandling.action` on Fiks Arkiv confirmation separately from `errorHandling.action` on rejection or a nonexistent recipient account. Grant the service owner `reject` if using the default error action. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Storage can reject Fiks Arkiv's default attempt to mark the instance complete during processing. Set `successHandling.markInstanceComplete` to `false` to skip that request and advance. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Fiks Arkiv now omits the instance owner classification unless you add `{ "source": "InstanceOwner" }` to `metadata.caseFileClassifications`. With this setting, shipments fail if the owner has neither an organization number (`ORGNR`) nor a national identity number (`PNR`). ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: `IFiksArkivConfigResolver.GetInstanceOwnerClassification` is replaced by `GetCaseFileClassifications`, which takes the instance and returns the whole configured list, and `FiksArkivDocumentMetadata` has `CaseFileAdministrativeUnit` as a sixth positional parameter. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Fiks Arkiv uses UTC, so submissions just after midnight in Norway can carry the previous day's date. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))
- Fiks Arkiv `dokumentobjekt` no longer carries a `systemID`. The value was the app's Fiks IO account id, the same on every shipment, so the archive assigns its own identifiers instead. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Fiks Arkiv omits `variantformat` unless configured. To keep the previous value, set `variant.code` to `P` and `variant.description` to `Produksjonsformat`. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))

### Fixed

- Fiks IO subscriptions keep receiving messages when a replacement connection fails to open. ([#20446](https://github.com/Altinn/altinn-studio/pull/20446))
- The order of entries in `presentationFields` and `dataFields` no longer causes missing presentation texts or data values. Duplicate ID errors identify the file, collection, data type and both paths. ([#20351](https://github.com/Altinn/altinn-studio/pull/20351))
- Breaking: Replace `altinn_app_lib_singing_get_service_owner_party` with `altinn_app_lib_signing_get_service_owner_party` in dashboards and alerts. ([#20335](https://github.com/Altinn/altinn-studio/pull/20335))
- Local app startup no longer logs spurious Maskinporten errors. ([#20338](https://github.com/Altinn/altinn-studio/pull/20338))

### Removed

- Breaking: Successful service tasks always advance. Replace `ServiceTaskResult.SuccessWithoutAutoAdvance()` or `ServiceTaskSuccessResult.AutoAdvanceProcess` with an idempotent send stage using `ServiceTaskContext.StepId`, then poll with `Defer` or wait for a mailbox reply. ([#20493](https://github.com/Altinn/altinn-studio/issues/20493))
- Breaking: `MaskinportenSettings` and `JwkWrapper` are internal. Use `IMaskinportenClient` for tokens ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
  - remove `ConfigureMaskinportenClient` and `WithMaskinportenConfig` calls
  - add scopes to the provisioned client or use `Altinn.ApiClients.Maskinporten` for a separate identity
- Failed service tasks now offer only “Try again”. Remove `service_task.back_button` overrides. ([#20326](https://github.com/Altinn/altinn-studio/pull/20326))
- Breaking: When upgrading from v7, `studioctl app upgrade` replaces most `Altinn.App.Core.Interface` references with `Altinn.App.Core.Internal` equivalents, such as `IProfileClient` for `IProfile` and `IAltinnPartyClient` for `IRegister`. Manually replace flagged `ITaskEvents` uses with `Altinn.App.Core.Features.Process` lifecycle handlers. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Replace `IText.GetText` with `IAppResources.GetTexts(org, app, language)`. `studioctl app upgrade v9` rewrites common uses but leaves entire files containing custom `IText` implementations or explicit `TextClient` references for manual migration. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Update `IDataClient` calls ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
  - replace `DeleteBinaryData` with `DeleteData` using `delay: false`
  - replace the `HttpRequest` overload with `UpdateBinaryData(instanceIdentifier, contentType, filename, dataGuid, stream)` using an `InstanceIdentifier` and a `Stream`
- Breaking: remove `IAppResources.GetApplication`, `GetApplicationXACMLPolicy` and `GetApplicationBPMNProcess`. Use `IAppMetadata.GetApplicationMetadata`, `GetApplicationXACMLPolicy` and `GetApplicationBPMNProcess` instead. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: `ValidationIssue.InstanceId` is gone. Use the ID of the instance being validated. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Replace `GET .../process/next` with `GET .../process` to find available actions. Send the selected action to `PUT .../process/next`. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))

## [9.0.0-preview.5] - 2026-09-04

### Added

- Breaking: `ALTINNAPP0800` blocks builds for missing service owner permissions in `policy.xml`. Even if `studioctl app upgrade v9` added baseline grants, check task actions such as `reject`, deny rules and `ALTINNAPP0801` warnings. ([ALTINNAPP0800](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0800/), [#20062](https://github.com/Altinn/altinn-studio/pull/20062))
- Service tasks can wait for external messages in a mailbox ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
  - use `HandleReplies` to continue or `ConcludeOnReplies` to finish
  - handle timeouts and operator closures with `onClosed`
  - finish early with `ServiceTaskOpeningStageResult.Conclude`
- A mailbox's `Timeout` starts when it opens (21-day maximum by default). If the original `WorkflowEngineCallback` code expires, `ForwardReply` can succeed while processing fails permanently, even if you rotated the code. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Resolve `IServiceTaskReplyForwarder` per message. Call `ForwardReply(mailboxId, serviceTaskType, payload, idempotencyKey)` using the source message ID as `idempotencyKey`, and check `ServiceTaskReplyForwardException.IsTransient` before retrying. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Register exactly one reply handler per mailbox to avoid build errors `ALTINNAPP0702` and `ALTINNAPP0703`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))

### Changed

- Breaking: The eFormidling client now ships in `Altinn.App.Core`, so remove the `Altinn.Common.EFormidlingClient` package reference. `studioctl app upgrade v9` updates plain `using` directives to import `IEFormidlingClient` from `Altinn.App.Core.EFormidling.Interface`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Drop the headers dictionary from `IEFormidlingClient` calls and await `UploadAttachment` without reading a Boolean. `CancellationToken` is optional. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- eFormidling sends as the service owner even without a signed-in user. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Catch `PlatformHttpException` for unsuccessful HTTP responses from `IEFormidlingClient`. Replace `WebException` parsing with `StatusCode`, `Response.Content` and `Response.ContentTruncated`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: In eFormidling Standard Business Documents, rename the types `Arkivmelding` to `ArkivmeldingMetadata` and `DPF` to `Dpf`. Keep the `Arkivmelding` property and the Noark 5 `Arkivmelding` type. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: In `arkivmelding` initializers, use lists for `Mappe.Basisregistrering`, `Basisregistrering.Dokumentbeskrivelse`, `Basisregistrering.Korrespondansepart` and `Dokumentbeskrivelse.Dokumentobjekt`, even for single values. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: eFormidling status types now belong to `Statuses` ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
  - replace `Content` with `Statuses.Entry`
  - replace `Sort` with `Statuses.SortInfo`
  - replace `Pageable` with `Statuses.PageInfo`
- Breaking: If an enabled eFormidling task uses the default `IEFormidlingService`, set `EFormidlingClientSettings.BaseUrl` or the app will fail to start. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- The eFormidling client emits telemetry, like the app's other HTTP clients, and no longer logs whole response bodies at debug level. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: The Noark 5, Standard Business Document and `Statuses` models are sealed. Use them directly or wrap them. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- On a platform `403`, workflow callbacks log the organization and service owner permissions to check in `config/authorization/policy.xml`. Look for `authorization.service_owner.denied` in traces. ([#20089](https://github.com/Altinn/altinn-studio/pull/20089))
- Breaking: Finish service task workflows before upgrading from preview.4. Pending steps fail permanently even with unchanged pipelines. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Stage IDs now depend on position. Remove names from `pipeline.Stage`, update dashboards for names like `ExecuteServiceTask: 0` and finish workflows before inserting, removing or reordering stages. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Use the builder passed to `Define` instead of constructing `ServiceTaskPipelineBuilder`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace custom service task and reply handler result subclasses with factory calls such as `Success`, `Completed` or `FailedRetryable`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: `IDataClient.GetBinaryData` now throws `PlatformHttpException` for missing data. Check for `HttpStatusCode.NotFound` instead of testing for `null`. ([#19923](https://github.com/Altinn/altinn-studio/issues/19923))
- Breaking: Fiks Arkiv waits for confirmation and stores receipts using the data type and filename in `receipt.confirmationRecord`. Let waiting instances finish before upgrading, then remove receipt-only feedback tasks. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#eformidling-og-fiks-arkiv-trenger-ikke-lenger-et-tilbakemeldingssteg), [#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Fiks Arkiv fails permanently on unreadable receipts or after seven days without one. Check with the archive whether it created the record before resending. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Fiks IO uses `klientKorrelasjonsId` for the reply address. Read the instance URL from the recipient reference in the arkivmelding and rename `IFiksArkivConfigResolver.GetCorrelationId` to `GetInstanceReference`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace `IFiksArkivResponseHandler` with the optional `IFiksArkivMessageHandler` ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
  - register it with `WithMessageHandler<T>()`
  - deduplicate `HandleMessage` side effects using `message.MessageId`
  - calling `process/next` inside the handler returns `409 Conflict`. With `successHandling.moveToNextTask: false`, advance manually after confirmation
- Breaking: Track Fiks Arkiv replies in service task traces instead of response handler and `process/next` spans. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace `IFiksArkivHost` with the Fiks Arkiv service task to send archive records. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))

### Fixed

- Disposing the stream from `IDataClient.GetBinaryData` or `IPdfGeneratorClient.GeneratePdf` now closes the HTTP response. ([#19857](https://github.com/Altinn/altinn-studio/issues/19857))
- `IEFormidlingClient.CreateMessage` and `GetMessageStatusById` now report an error for empty or malformed JSON responses instead of returning `null`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- The eFormidling task reports the integration point's explanation for rejected requests. The workflow engine retries timeouts, rate limits and server errors. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: An unset `Basisregistrering.ArkivertDato` no longer produces an archive date of `0001-01-01`. Handle `null` when reading the date. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Arkivmelding elements follow Noark 5 ordering and `journaldato` contains only the date. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- The eFormidling client no longer drops the last path segment of a `BaseUrl` without a trailing slash. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))

### Removed

- Breaking: Use the integration point's REST API for capabilities, conversations, subscriptions, bulk status checks and outgoing message searches. Replace the removed `IEFormidlingClient` methods and `Capabilities`, `Conversation` and `CreateSubscription` models. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Replace calls to `Altinn.EFormidlingClient.Extensions.HttpClientExtension` with `HttpClient.SendAsync` and set headers on the `HttpRequestMessage`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Remove `WithResiliencePipeline` and `FiksIOConstants.UserDefinedResiliencePipelineId`. Direct `IFiksIOClient.SendMessage` calls need your own retry policy, while the workflow engine retries transient Fiks Arkiv failures. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: remove the obsolete `Altinn.App.Core.Interface.IData` interface. Use `Altinn.App.Core.Internal.Data.IDataClient` instead. ([#19922](https://github.com/Altinn/altinn-studio/issues/19922))

## [9.0.0-preview.4] - 2026-08-11

### Added

- `ServiceTaskResult.Defer(delay, reason)` reruns the task after `delay` without saving changes, so save them in an earlier stage. `workflow.waitingReason` shows the reason, and the step fails when total waiting time exceeds `ProcessStepOptions.WaitBudget`. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- `ServiceTaskContext` exposes `Attempt` and `Wait` for retries and waits. Use `StepId` as the idempotency key for a single external call. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Save progress between service task stages with `IPipelineServiceTask.Define`, `Stage` and `Finally`. Renaming stages while workflows are active can permanently fail callbacks. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- To fix `ALTINNAPP0700`, implement `IPipelineServiceTask` directly instead of overriding `Define` on `IServiceTask`. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Use `ServiceTaskContext.ExecutionReferenceTime` to give a service task the same timestamp on every retry. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Build error `ALTINNAPP0701` flags an incomplete `AddEFormidling()` registration. Add `.WithMetadata<T>()` or explicitly discard the result if you supply your own `IEFormidlingService`. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- The waiting reason shows the latest eFormidling shipment status. The instance records `eFormidlingShipmentStatus` when polling ends. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

### Changed

- Breaking: `studioctl app upgrade v9` replaces `AddEFormidlingServices` and `AddEFormidlingServices2` with `AddEFormidling().WithMetadata<T>()` and `WithReceivers<T>()` for custom receivers. It drops the configuration argument, so restore custom settings with `WithConfig(...)`. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- Breaking: eFormidling waits for delivery and fails on rejection or expiry after about two hours. Let waiting instances finish before upgrading, then remove feedback tasks flagged by `studioctl app upgrade v9` if they only wait for receipts. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#eformidling-og-fiks-arkiv-trenger-ikke-lenger-et-tilbakemeldingssteg), [#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Implement `IEFormidlingService.GetEFormidlingShipmentStatus` and accept `CancellationToken` on both methods. Return an `EFormidlingShipmentStatus` with `State` set to `Pending`, `Delivered` or `Failed`. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: To avoid startup failure, supply valid eFormidling settings, declare each shipment's data types and register the services required by enabled tasks. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- Breaking: `PlatformHttpException.Response` is now a `PlatformHttpResponse` ([#19795](https://github.com/Altinn/altinn-studio/issues/19795))
  - check `ContentTruncated` because `Content` stops at 16,384 characters
  - only `Authorization`, `Proxy-Authorization`, `Cookie` and `Set-Cookie` are redacted. Binary responses are summarized
  - `studioctl app upgrade v9` updates constructors, replaces `CreateAsync` with `Create` and flags unsupported calls
- Breaking: Pass `WorkflowId` and `StepId` as `Guid` values when constructing `ServiceTaskContext`, including in tests. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Replace `Instance` with `IInstanceDataAccessor` in `IEFormidlingMetadata`, `IEFormidlingReceivers` and `IEFormidlingService.SendEFormidlingShipment`. Pass the task configuration to `SendEFormidlingShipment`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Breaking: Update custom Fiks Arkiv implementations manually ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
  - in `IFiksArkivPayloadGenerator.GeneratePayload`, replace `Instance` with `executionReferenceTime` and `IInstanceDataAccessor`
  - implement `IFiksArkivPayloadGenerator.ValidateConfiguration`
  - accept the accessor in `GetArchiveDocumentMetadata` and `GetRecipient`
- Breaking: Update `IFiksArkivHost.GenerateAndSendMessage` to take the message type, sender reference, execution reference time and active `IInstanceDataMutator`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- The default Fiks Arkiv generator preserves archive dates across retries. Custom generators should derive dates from `executionReferenceTime`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))

### Fixed

- Maskinporten now falls back to `Authority` for failed issuer lookups or empty `issuer` values without delaying each request by ten seconds. Cancelling a request no longer stops metadata refreshes. ([#19653](https://github.com/Altinn/altinn-studio/issues/19653))
- eFormidling delivery confirmation no longer advances the process twice. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

### Removed

- Breaking: `DefaultEFormidlingService` is now internal. Register your own `IEFormidlingService` to customize delivery. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Remove eFormidling reminder subscriptions. The task checks delivery itself. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Apps no longer expose `POST /api/v1/eventsreceiver` or support `IEventHandler`, `IEventsSubscription` and `IEventSecretCodeProvider`. Move timers to service tasks or provide an endpoint for incoming events. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

## [9.0.0-preview.3] - 2026-07-29

### Added

- Support several custom recipients on a correspondence notification. `WithRecipientOverride` now accumulates and can be chained; `WithRecipientOverrides` adds several at once. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- When retrying single-recipient correspondence ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - reuse a nonempty `CorrespondenceRequest.IdempotentKey` or `WithIdempotentKey(Guid)` value
  - supply fresh streams for uploads and reuse IDs in `ExistingAttachments`
  - treat duplicate `409 Conflict` responses in `CorrespondenceRequestException` as already sent
- Add `MaskinportenTokenRequest` overloads to `IMaskinportenClient.GetAccessToken`/`GetAltinnExchangedToken` and `UseMaskinportenAuthorization`/`UseMaskinportenAltinnAuthorization`, supporting the `consumer_org`, `resource` (RFC 8707) and system user `authorization_details` (RFC 9396) grant claims. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Changed

- Breaking: `CorrespondenceNotification.CustomRecipient` is now `CustomRecipients`, a list. Repeated `WithRecipientOverride` calls keep every recipient instead of only the last. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: `WithResourceId` returns `ICorrespondenceRequestBuilderSendersReference`; the now-empty `ICorrespondenceRequestBuilderSender` step is gone. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Custom `ICorrespondenceRequestBuilder` implementations must add `WithIdempotentKey(Guid)` even without retries. For `ICorrespondenceNotificationBuilder`, implement `WithRecipientOverrideIfConfigured`, `WithRecipientOverrides` and `WithOverrideRegisteredContactInformation`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: `CorrespondencePayloadBase` has an internal constructor. Use `SendCorrespondencePayload` with a request or `GetCorrespondenceStatusPayload` with a correspondence ID, supplying a non-null authentication method. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Custom `IMaskinportenClient` implementations must implement the `MaskinportenTokenRequest` overloads of `GetAccessToken` and `GetAltinnExchangedToken`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Breaking: Check telemetry filters for new Maskinporten attributes such as `maskinporten.consumer_org` and `maskinporten.systemuser_external_ref`, which can identify consumers and system users. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Breaking: Maskinporten sorts scopes and removes duplicates. Supply at least one nonblank scope to avoid `ArgumentException` when registering authorization or requesting tokens. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- If supplied, Maskinporten `Resource` must be an absolute URI without a fragment. `MaskinportenSystemUser.ExternalRef` accepts up to 255 characters from `a–z`, `A–Z`, `0–9`, `øØæÆåÅ`, `_` and `-`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Fixed

- Each Maskinporten token request and Altinn token exchange has its own 30-second timeout. Caller cancellation raises `OperationCanceledException`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Maskinporten debug logs no longer expose the grant assertion signature. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Removed

- Breaking: Replace `CorrespondenceAuthorisation` and token factories with `CorrespondenceAuthenticationMethod.Default()` or `.Custom(factory)`. The default requests `altinn:serviceowner`, `altinn:correspondence.write`, `altinn:serviceowner/instances.read` and `altinn:serviceowner/instances.write`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Remove obsolete correspondence fields ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - remove `Sender` from requests only. `GetCorrespondenceStatusResponse.Sender` remains available
  - remove `AllowSystemDeleteAfter` and `RequestedSendTime` from requests and responses
- Breaking: Replace `WithRecipientToOverride` and `WithCorrespondenceNotificationRecipients` ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - build recipients on `ICorrespondenceNotificationOverrideBuilder` with `WithOrganizationNumber`, `WithNationalIdentityNumber` or contact details
  - on `ICorrespondenceNotificationBuilder`, pass a builder to `WithRecipientOverride` or call `Build()` on each builder and pass the recipients to `WithRecipientOverrides`
- Breaking: Replace `CorrespondenceNotification.CustomNotificationRecipients` and `CorrespondenceNotificationRecipientWrapper` with `CorrespondenceNotification.CustomRecipients`. Registered contacts also receive notifications unless you set `OverrideRegisteredContactInformation` to `true`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Remove `CorrespondenceNotificationRecipient.IsReserved`, which the client never sent. Set `CorrespondenceRequest.IgnoreReservation` only to override recipients' reservations against digital communication. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Pass a stream to `ICorrespondenceAttachmentBuilder.WithData`, wrapping byte arrays in a `MemoryStream`. Remove `CorrespondenceAttachment.DataLocationType` and `WithDataLocationType`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Replace `UseMaskinportenAuthorisation` and `UseMaskinportenAltinnAuthorisation` with `UseMaskinportenAuthorization` and `UseMaskinportenAltinnAuthorization`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

## [9.0.0-preview.2] - 2026-07-01

### Added

- The workflow engine retries individual steps. Make process hooks and service tasks idempotent to avoid repeating external actions. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Add process hook interfaces `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, `IOnTaskAbandonHandler`, and `IOnProcessEndingHandler`. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Add `GlobalPageSettings` model and `IAppResources.GetGlobalUiSettings()` for reading global UI settings in backend code. ([#19123](https://github.com/Altinn/altinn-studio/pull/19123))

### Changed

- Breaking: Process transitions require the workflow engine. Grant the service owner `write` access on every task in `policy.xml`. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Breaking: Update `IServiceTask` implementations ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
  - import `Altinn.App.Core.Features.Process`
  - replace `FailedAbortProcessNext()` with `FailedRetryable(message)` for transient failures or `FailedPermanent(message)` otherwise. Both stop advancement
  - replace `FailedContinueProcessNext()` with `ServiceTaskResult.Success("reject")` to preserve rejection routing. This now saves pending data changes
- Breaking: Update references to `Microsoft.OpenApi` 2 and replace `Microsoft.OpenApi.Models` imports with `Microsoft.OpenApi`. `studioctl app upgrade v9` updates `Program.cs`. ([#19118](https://github.com/Altinn/altinn-studio/pull/19118))

### Fixed

- PDFs now respect `hideAppNameInPdf` in the global `ui/Settings.json` file. ([#18402](https://github.com/Altinn/altinn-studio/issues/18402))

### Removed

- Breaking: remove `IProcessTaskStart`, `IProcessTaskEnd`, and `IProcessTaskAbandon` in favor of the new `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, and `IOnTaskAbandonHandler` hooks. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))

## [9.0.0-preview.1] - 2026-06-08

### Added

- `Altinn.App.Api` includes the matching app frontend. ([#18947](https://github.com/Altinn/altinn-studio/pull/18947))

### Changed

- Breaking: Keep `MaskinportenSettings` and the default `IMaskinportenClient` for Studio's provisioned client. Use separate settings and HTTP client registrations for custom credentials. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781))

### Removed

- Breaking: `EformidlingStatusCheckEventHandler` is gone and `EformidlingStatusCheckEventHandler2` is internal. Use `AddEFormidlingServices` or `AddEFormidlingServices2` instead of registering the handlers yourself. ([Altinn/app-lib-dotnet#1143](https://github.com/Altinn/app-lib-dotnet/issues/1143))
- Breaking: `Altinn.App.Core` no longer includes `Altinn.ApiClients.Maskinporten`. Reference the package directly if you still need it or use the built-in `IMaskinportenClient`. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781))
- Breaking: Remove `AddMaskinportenJwkTokenProvider` calls and replace `IMaskinportenTokenProvider`, `MaskinportenJwkTokenProvider` and `IX509CertificateProvider` with `IMaskinportenClient`. Register a JWK in Maskinporten if you used a certificate. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781), [Altinn/app-lib-dotnet#1143](https://github.com/Altinn/app-lib-dotnet/issues/1143))
