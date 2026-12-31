# Changelog

All notable changes to the Altinn app backend packages and the app frontend will be documented in this file.
Folders in `src/App` with their own `CHANGELOG.md` are released separately.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Entries should describe only user-facing functionality in clear, user-friendly language; omit implementation details that do not affect how people use the product.
Section ordering: Added, Changed, Fixed, Removed, Security, Deprecated.

## [Unreleased]

### Added

- Immutable types for the application metadata in `Altinn.App.Core.Models.Immutable`, such as `ApplicationMetadata` and `DataType`, with data types and fields by id. `ToLegacy()` returns the old mutable type for code that still needs it. ([#22794](https://github.com/Altinn/altinn-studio/pull/22794))
- `ImmutableKeyedList<TKey, TValue>` and `ImmutableOrderedDictionary<TKey, TValue>` in `Altinn.App.Core.Models.Immutable.Utils`: a list whose items are also found by a key read from each item, and a dictionary that keeps insertion order. The immutable application metadata uses them, such as for its data types by id. ([#22794](https://github.com/Altinn/altinn-studio/pull/22794))
- `IAppFiles` gives your app's own files as the app reads them: the immutable `ApplicationMetadata`, the policy and the process definition. ([#22806](https://github.com/Altinn/altinn-studio/pull/22806))
- `Expression` takes a `List<Expression>` of arguments again, as in v8, so code that builds the arguments in a list compiles unchanged. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
- `IAppFiles.UiFolders` gives the parsed layouts of the layout folders. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
- Nine `ExpressionFunction` members for the functions only the frontend has, such as `displayValue` and `formatNumber`, so the app can name them in its startup errors. A `switch` over `ExpressionFunction` in your app may need cases for them. ([#22792](https://github.com/Altinn/altinn-studio/pull/22792))

### Changed

- Breaking: A data type in `applicationmetadata.json` with the misspelled `allowedContributers` fails the build (ALTINNAPP0605). Rename it to `allowedContributors`, and merge the values if the data type has both. ([#22794](https://github.com/Altinn/altinn-studio/pull/22794))
- Breaking: The app doesn't start if a data type in `config/applicationmetadata.json` lists anything in the misspelled `allowedContributers`. Rename it to `allowedContributors`, and merge the values if the data type has both. ([#22795](https://github.com/Altinn/altinn-studio/pull/22795))
- Breaking: The application metadata from `IAppMetadata`, and the app's endpoint for it, no longer has `created`, `createdBy`, `lastChanged`, `lastChangedBy`, `versionId` and `storageAccountNumber`. Studio and Storage set these when the app is deployed. ([#22795](https://github.com/Altinn/altinn-studio/pull/22795))
- Breaking: The app doesn't start if `config/applicationmetadata.json` has no `org`, or has null in `keywords` or `contactPoints`. ([#22795](https://github.com/Altinn/altinn-studio/pull/22795))
- Breaking: The app doesn't start if two entries in `dataTypes`, `dataFields` or `presentationFields` in `config/applicationmetadata.json` have the same `id`, or one has no `id`. ([#22795](https://github.com/Altinn/altinn-studio/pull/22795))
- The feature flags in the application metadata are read when the app starts. Only in Development do they change when the configuration reloads; elsewhere, restart the app. ([#22795](https://github.com/Altinn/altinn-studio/pull/22795))
- The application metadata from `IAppMetadata`, and the app's endpoint for it, has an empty list or object instead of `null` for a list the file leaves out, except `allowedContentTypes` and `rowsPerPageOptions`. ([#22795](https://github.com/Altinn/altinn-studio/pull/22795))
- Breaking: `IAppMetadata.ApplicationMetadata` returns a new copy on every read, so changing it no longer changes what the rest of the app reads. ([#22806](https://github.com/Altinn/altinn-studio/pull/22806))
- Breaking: The app no longer reads an `IAppMetadata` your app registers itself, so the application metadata comes only from `config/applicationmetadata.json` and the values the app adds at runtime. Move what your implementation changed into that file. ([#22806](https://github.com/Altinn/altinn-studio/pull/22806))
- Breaking: The `UniqueSignatureAuthorizer` constructor takes `IAppFiles` instead of `IAppMetadata`. ([#22806](https://github.com/Altinn/altinn-studio/pull/22806))
- Breaking: The app doesn't start if a layout can't be read, such as a page that `Settings.json` lists but that doesn't exist, or a component with invalid settings. In Development, the app keeps the previous layouts until you fix the files. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
- Breaking: A layout folder with pages or a `pdfLayoutName` needs a `defaultDataType` that names a data type in `config/applicationmetadata.json`, case-sensitive, or the app doesn't start. There is no fallback to the first data type with `appLogic`. A custom receipt without one logs a warning, and the built-in receipt is shown. `studioctl app upgrade v9` checks this. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
- Breaking: Layout classes, such as `GridComponent` and `LayoutModel`, are read-only, and your app can't subclass them: ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
  - use `Children` instead of `ChildReferences`, and `RepeatingChildren` instead of `RepeatingChildReferences`
  - lists such as `GridComponent.Rows` and `Expression.Args` are `ImmutableArray`, and `DataModelBindings` and `TextResourceBindings` are `ImmutableOrderedDictionary`; check `IsLiteralValue` instead of `Args == null`
  - use `DefaultDataTypeId` instead of `DefaultDataType`, and `GetDefaultDataTypeId()` instead of `GetDefaultDataType()`
- Breaking: A layout where a component contains itself, directly or through other containers, fails to load. Remove the loop from the layout. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
- Breaking: The app doesn't start if a layout: ([#22792](https://github.com/Altinn/altinn-studio/pull/22792))
  - uses a function that neither the frontend nor the backend has
  - uses a frontend-only function, such as `displayValue`, in `hidden`, `removeWhenHidden` or `hiddenRow`, or in `required` with `RequiredValidation` on
  - has a subform whose `layoutSet` doesn't exist, or a component id twice
  - names a data type that isn't in `config/applicationmetadata.json`
- Breaking: The app doesn't start if an expression validation in `models/*.validation.json` uses a frontend-only function, such as `displayValue`, or a function that neither the frontend nor the backend has. ([#22792](https://github.com/Altinn/altinn-studio/pull/22792))
- The app logs a warning for a page that neither `pages.order` nor `pages.groups` lists, and for a layout folder without `Settings.json`. ([#22792](https://github.com/Altinn/altinn-studio/pull/22792))

### Fixed

- A form whose layout has a Grid row with `"cells": null` no longer fails to load. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))
- When the app saves data as XML, it keeps what reading the XML back gives. A property left out of the XML, because it is empty, equals its `[DefaultValue]`, or `ShouldSerialize{Name}()` or `{Name}Specified` says so, keeps its initial value. Empty rows in `[XmlElement]` lists and arrays are removed, and a `DataType = "date"` value loses its time. ([#22722](https://github.com/Altinn/altinn-studio/issues/22722))
- Saving a list or array of texts that contains characters XML cannot hold no longer fails. The characters are replaced with �, as they already were in single texts. ([#22722](https://github.com/Altinn/altinn-studio/issues/22722))
- After going from one instance to another without reloading the page, the app shows the owner and the latest changes of the instance that is open, not of the first one. Only what the page showed was wrong, not what was saved. ([#22766](https://github.com/Altinn/altinn-studio/pull/22766))

### Removed

- Breaking: Remove the parsers of layout components other than `PageComponent.Parse`, such as `GridComponent.Parse` and `ClaimChildren`, `RepeatingGroupRowComponent.FromGroup`, and the `Expression` constructor taking `Expression[]`. Use `PageComponent.Parse`, `RepeatingGroupComponent.RowComponent` and arguments such as `[arg1, arg2]`. ([#22789](https://github.com/Altinn/altinn-studio/pull/22789))

### Deprecated

- `IAppMetadata` is obsolete. Use `IAppFiles` instead, and call `ToLegacy()` on its `ApplicationMetadata` where you need the mutable type. ([#22806](https://github.com/Altinn/altinn-studio/pull/22806))

## [9.0.0-preview.20] - 2026-12-22

### Added

- HTTP request spans show the process outcome, the task IDs and task types it moved between, time spent validating and saving, and counts of validation issues, saved data changes and outbound HTTP calls. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- The `FailedRetryable` and `FailedPermanent` results of service tasks, stages and process handlers take the exception behind the failure. The app libraries log the failure once with it, as an error when it is permanent and as a warning when the workflow engine retries it, so a handler doesn't need to log it. ([#22731](https://github.com/Altinn/altinn-studio/pull/22731))

### Changed

- Breaking: A v9 app gets its platform settings from Altinn Studio or `studioctl` and does not start without them. Run it locally with `studioctl app run`, or have `studioctl` on `PATH` when you use `dotnet run` or start it from an IDE. ([#22365](https://github.com/Altinn/altinn-studio/pull/22365), [#22373](https://github.com/Altinn/altinn-studio/pull/22373))
- Breaking: `PlatformSettings`, `GeneralSettings` and `AppSettings` have no default values for platform addresses, `HostName` and `EFormidlingSender`. Tests that create these classes must set the values they use. ([#22373](https://github.com/Altinn/altinn-studio/pull/22373))
- Breaking: New v9 apps have no Dockerfile, since Studio supplies one. A deployed v9 app does not run as root and can write files only to `/tmp`. `studioctl app upgrade v9` updates your app's Dockerfile, or removes it if the app doesn't need its own. ([#19786](https://github.com/Altinn/altinn-studio/issues/19786), [#22377](https://github.com/Altinn/altinn-studio/pull/22377))
- Breaking: The app libraries' C# names use US spelling, such as `IFileAnalyzer`, `LookUpOrganization` and `InstantiationInstance`. Routes and JSON keep their names. `studioctl app upgrade v9` renames them in your code. ([#19797](https://github.com/Altinn/altinn-studio/issues/19797), [#19784](https://github.com/Altinn/altinn-studio/issues/19784))
- Breaking: `IPersonClient.GetPerson` takes an optional `authenticationMethod` before its cancellation token. Pass the token by name (`cancellationToken:`), and add the parameter to your own implementation. ([#18735](https://github.com/Altinn/altinn-studio/pull/18735))
- Breaking: The methods of `IOrderDetailsCalculator` and most of `IPaymentProcessor`'s take a `CancellationToken`. `studioctl app upgrade v9` adds it to your implementations. ([#20334](https://github.com/Altinn/altinn-studio/issues/20334))
- Breaking: The `IAppResources` methods for layout sets, such as `GetLayouts` and `GetLayoutSets`, are removed. Use `GetLayoutsInFolder`, `GetLayoutSettingsForFolder` or `GetLayoutModelForFolder` with the name of the UI folder, which for a task is its ID. ([#17699](https://github.com/Altinn/altinn-studio/issues/17699))
- Breaking: The app libraries use OpenTelemetry 1.22 and no longer include the OpenTelemetry instrumentation packages for ASP.NET Core, HttpClient and the runtime, whose telemetry .NET now emits itself. An app that calls them, such as `AddAspNetCoreInstrumentation`, references the package or removes the call. ([#22715](https://github.com/Altinn/altinn-studio/pull/22715))
- Breaking: HTTP requests the app sends carry the baggage of `Activity.Current` instead of OpenTelemetry's `Baggage.Current`. An app that passes baggage on to the services it calls sets it with `Activity.AddBaggage`. ([#22715](https://github.com/Altinn/altinn-studio/pull/22715))
- Request spans no longer carry exception events. A failed request still has `error.type`, and its exception is logged at ERROR. ([#22715](https://github.com/Altinn/altinn-studio/pull/22715))
- Breaking: The app libraries use Swashbuckle 11 and `Microsoft.OpenApi` 3: ([#22694](https://github.com/Altinn/altinn-studio/pull/22694))
  - remove the app's own `Swashbuckle.AspNetCore` reference, which `studioctl app upgrade v9` does
  - replace `using Microsoft.OpenApi.Models` and the other `Microsoft.OpenApi.*` namespaces with `Microsoft.OpenApi`
  - update Swagger filters, such as an `IOperationFilter`, to the version 3 API
- Fiks IO uses KS.Fiks.IO.Client 8. ([#22694](https://github.com/Altinn/altinn-studio/pull/22694))
- Fiks Arkiv subscribes even when the workflow engine or signing is unavailable. Each replica retries one reply at a time, waiting up to 30 seconds between attempts until the engine accepts or permanently rejects it. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Fiks Arkiv logs the first forwarding failure and a reminder every ten minutes at ERROR with the exception, message ID and reply address. Intermediate retries log at DEBUG. Successful forwarding logs the elapsed time at INFO. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- In production, Fiks Arkiv retries unexpected errors such as failed Dokumentlager downloads and decryption failures indefinitely. Each unreadable reply blocks one replica from receiving other replies, so intake stops if all replicas are blocked. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: `FiksIOSettings.ApiHost` must use HTTPS on port 443. Omit the setting to use the default KS endpoint for your environment. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: The default Fiks IO client now requires `IHttpClientFactory`. If your standalone host calls `AddFiksIOClient()` and doesn't already register the factory, call `services.AddHttpClient()`. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: Fiks IO subscriptions pick up changed settings on the next `Reconnect()`. Fiks Arkiv reconnects automatically on its next health check. Standalone listeners must retry `OnMessageReceived()` if registration fails. After registration, check `IsHealthy()` periodically and call `Reconnect()` when it returns false. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Fiks IO `SendMessage` uses the current credentials immediately, even inside a listener. It sends over HTTP without opening or repairing a RabbitMQ connection. Invalid credentials can stop sends even if the existing subscription still works. Use `Responder.Respond` to reply from the original account. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: Fiks IO listeners must acknowledge or reject each message to receive the next. If the listener throws first, the default client requeues the message after five seconds. With a delivery limit of three, repeated failures can dead-letter it within 20 seconds. A second settlement attempt throws `InvalidOperationException` even if the first failed. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Fiks IO: the app fetches one message at a time instead of its whole queue. When the connection closes, for example on a restart, only the message being handled counts toward Fiks IO's delivery limit, not every message fetched behind it. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Fiks Arkiv: the default payload generator drops folders, replaces `\`, the colon of a drive prefix such as `C:` and characters XML cannot hold with `_`, and uses the data type's name for `mimetype`, `META-INF`, `.`, `..` and names over 65,535 UTF-8 bytes. A document named `arkivmelding.xml` is numbered. The archive record names the files as sent. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Fiks Arkiv: the step fails immediately if a custom payload generator omits `arkivmelding.xml`, leaves a file unnamed, repeats a file name or uses one Fiks IO refuses. The app retries a 404 from the send API. An all-zero recipient ID ends the task through `errorHandling`, like an unknown recipient. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- When connecting to RabbitMQ, the app reads its account's public key from the Fiks IO catalog and logs an error if its private key does not match. If the catalog host does not answer, connecting waits up to 100 seconds before it goes on. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: The default Fiks IO client throws `InvalidOperationException` if a listener calls `Reconnect`, `OnMessageReceived` or `DisposeAsync` on that client. Make these calls outside the listener. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: `FiksIOMessageResponder.NackWithRequeue` is renamed `RejectWithRequeue`. Each requeue counts toward Fiks IO's delivery limit. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Breaking: V9 app spans use area and operation names. Update queries and alerts, keeping the old names for v8. For process lookups, use `process.get_next_task` and the task IDs on the request span. ([Span name mapping](https://github.com/Altinn/altinn-studio/pull/22686), [#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: For process changes, actions, validation, party lookups and correspondence, query span attributes or correlated logs instead of span events. Under `Logging:LogLevel` in `appsettings.json`, set `Altinn.App.Diagnostics` to `Information` for all five or `Altinn.App.Diagnostics.Process` for process changes only. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Fiks IO telemetry follows the OpenTelemetry messaging conventions: ([Messaging conventions](https://opentelemetry.io/docs/specs/semconv/messaging/), [#22691](https://github.com/Altinn/altinn-studio/pull/22691))
  - spans `fiks.send` and `fiks.receive` are `send` (CLIENT) and `process` (CONSUMER)
  - `altinn.fiks.message.id`, `.correlation_id` and `.recipient` are `messaging.message.id`, `messaging.message.conversation_id` and `messaging.destination.name`, and the `Telemetry.Labels` constants for them are removed
  - metrics `altinn.app_lib.fiks.messages.sent` and `.received` are `messaging.client.sent.messages` and `messaging.client.consumed.messages`, and `messaging.process.duration` is new
- Breaking: `PlatformHttpException.Message` is the status and reason phrase, without the response body, since failures are logged with their message. Read the body from `Response.Content`. ([#22691](https://github.com/Altinn/altinn-studio/pull/22691))
- Breaking: `Telemetry.Metrics.CreateName` names the app's own metrics `altinn.app_custom.<name>` instead of `altinn_app_<name>`. Update queries and alerts on those metrics in Application Insights. ([#22691](https://github.com/Altinn/altinn-studio/pull/22691))
- Breaking: App library logs use constant messages and name their values after the span attributes, such as `altinn.instance.guid`, `altinn.process.task.id` and `http.response.status_code`, instead of names like `InstanceGuid` or `statusCode`. A failure is logged once, at error level and with its exception. Update queries and alerts on log properties. ([Telemetry guide](https://github.com/Altinn/altinn-studio/blob/main/docs/observability.md), [#22691](https://github.com/Altinn/altinn-studio/pull/22691))
- Expected process and save conflicts and validation failures leave span status unset. Use `error.type` and the correlated error log to investigate failures. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- When users can read stored PDFs (`ref-data-as-pdf`), the app renders `pdf` and `subformPdf` previews with the service owner’s permissions. Other previews use the user’s permissions, and `authContext` still reflects the current task. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-en-viser-det-tjenesteeieren-kan-se), [#22259](https://github.com/Altinn/altinn-studio/issues/22259))
- Breaking: The controllers of `Altinn.App.Api`, such as `InstancesController`, and their models and helpers, such as `DataPatchRequest`, are internal. The endpoints stay the same. `studioctl app upgrade v9` lists the code to change and what to write instead. ([#22740](https://github.com/Altinn/altinn-studio/pull/22740))
- Breaking: Remove `app.UseDefaultSecurityHeaders()`, which is no longer public. `app.UseAltinnAppCommonConfiguration()` sets the headers. An app that sets up its own request pipeline calls that instead, or sets the headers itself. `studioctl app upgrade v9` reports the call. ([#22740](https://github.com/Altinn/altinn-studio/pull/22740))
- Breaking: `GET` on an instance's `signing`, `signing/organizations` and `signing/data-elements` no longer returns the result as XML. Send `Accept: application/json` if your system asks for XML. ([#22740](https://github.com/Altinn/altinn-studio/pull/22740))
- Breaking: `InstantiationValidationResult` is a sealed record, so a validator can no longer subclass it; pass extra details as `CustomTextParameters` instead. Two results compare by value, and `ToString()` lists the result's properties. ([#22736](https://github.com/Altinn/altinn-studio/pull/22736))

### Fixed

- Fiks Arkiv keeps the app running and retries registration if Fiks IO is unavailable at startup. If the broker cancels the subscription or an acknowledgement or rejection fails, Fiks Arkiv reconnects on the next health check. It checks every 15 seconds while connected. ([#22698](https://github.com/Altinn/altinn-studio/pull/22698))
- Rendering a PDF no longer saves what `ProcessDataRead` changed in a subform entry. ([#22259](https://github.com/Altinn/altinn-studio/issues/22259))
- The app no longer skips calculations at task start or data cleanup at task end for data types with `actionRequiredToRead`. ([#22257](https://github.com/Altinn/altinn-studio/issues/22257))
- Spans that create or check a notification condition token name the instance with `altinn.instance.guid`, not `altinn.notification.order.id`. ([#22691](https://github.com/Altinn/altinn-studio/pull/22691))
- `PUT process/next` answers 400 instead of 500 when an action handler fails the action as a bad request, as the actions endpoint does. ([#22691](https://github.com/Altinn/altinn-studio/pull/22691))

### Removed

- Breaking: `IProcessEngine` is no longer public. Move an instance's process with `PUT .../process/next`, or wait for an external system in a service task's `ExternalStage`. ([#18735](https://github.com/Altinn/altinn-studio/pull/18735))
- Breaking: If you call an app's API directly, use `GET .../api/layouts/{folder}` and `GET .../api/layoutsettings/{folder}`. The endpoints for layout sets and for layouts without a folder no longer work, and `POST .../pages/order` is removed. ([#17699](https://github.com/Altinn/altinn-studio/issues/17699))
- Breaking: Replace obsolete APIs ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
  - `studioctl app upgrade v9` replaces awaited `IAppMetadata` getters with properties
  - use `IDataClient.GetFormData(instance, dataElement)` and `GetBinaryData(instanceOwnerPartyId, instanceGuid, dataId)`
  - replace `UserActionResult.AddUpdatedDataModel` with `await context.DataMutator.ReplaceFormData(dataElementIdentifier, model)`
  - inject `IAuthenticationContext` instead of `UserHelper`
  - replace `ValidationIssue.CustomTextParams` with `CustomTextParameters` keyed by variable name
- Breaking: Remove the `user` argument when constructing `UserActionAuthorizerContext` and read `Authentication` instead of `User`. ([#22124](https://github.com/Altinn/altinn-studio/issues/22124))
- Breaking: `Activity.SetUsername` and `Telemetry.Labels.UserName` are removed, since usernames don't belong in telemetry. Identify the user with `enduser.id` instead. ([#22691](https://github.com/Altinn/altinn-studio/pull/22691))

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

- Breaking: A v9 app's deployment settings are in `deployment/app.yaml`, and `deployment/values*.yaml` no longer apply. New apps have no `deployment` folder and get the runtime's defaults. `studioctl app upgrade v9` writes the file from the app's values. ([#22654](https://github.com/Altinn/altinn-studio/pull/22654))
- Breaking: Apps export telemetry only over OpenTelemetry (OTLP), to the collector in `OTEL_EXPORTER_OTLP_ENDPOINT`, which the runtime and studioctl set. Without it, the app exports nothing. Telemetry still reaches the service owner's Application Insights, through the runtime's collectors. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Span, log and resource attributes have new names, such as `altinn.instance.guid`, `altinn.process.task.id` and `enduser.id`, and the `Telemetry.Labels` constants use the new values. Update queries and alerts that use the old names. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: Apps keep every trace, and the runtime's collectors sample. `OTEL_TRACES_SAMPLER` and a sampler set in `RegisterCustomAppServices` no longer apply. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: The library's metrics come from the meter `Altinn.App` and have `altinn.app_lib.` names, such as `altinn.app_lib.instances.created`. A failure is in `error.type` instead of `result`. v8 apps keep the old names, so queries should read both. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: The app's version reaches telemetry only as `service.version`, which the runtime sets, and no longer from `AppSettings:AppVersion`. `Telemetry.ActivitySource` and `Telemetry.Meter` have no version, and the `Telemetry` constructor takes only the `AppIdentifier`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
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
- ASP.NET Core's own log records reach the collector only from Warning. The console still gets them all. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- In Application Insights, v9 apps' telemetry differs from v8's: ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
  - logs below Warning are not kept by default
  - request counts are those of the kept traces: count with metrics
  - request names start with `/`, as in `POST /{org}/{app}/instances`

### Fixed

- `altinn.app_lib.processes.ended` and `altinn.app_lib.processes.duration` record process completions and durations again. `altinn.app_lib.processes.started` now counts a process only after its start is saved successfully. ([#20672](https://github.com/Altinn/altinn-studio/issues/20672))
- `altinn.app_lib.data.patched` counts each form data patch request once, with `error.type` on failures. It had recorded nothing since 8.5. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- A request's span carries the instance's `altinn.instance.guid`, so searching traces by instance also finds the request that worked on it. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))

### Removed

- Breaking: The experimental components `SimpleTable` and `AddToList` are removed, with the feature flag `SimpleTableEnabled`. Use `RepeatingGroup` for `AddToList` and model-backed `SimpleTable` rows, or use `List` with `secure: true` and an `IInstanceDataListProvider` for external `SimpleTable` rows. ([#22046](https://github.com/Altinn/altinn-studio/issues/22046))
- Breaking: Replace the Application Insights SDK with `ILogger`, `ActivitySource` or `Meter` and port processors to OpenTelemetry. `studioctl app upgrade v9` removes `ApplicationInsights`, `UseOpenTelemetry` and `UseOpenTelemetryCollector` settings and flags code using `IdentityTelemetryFilter` or `HealthTelemetryFilter`. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: `LoadAppConfig()` is removed, with `RUNTIME_APP_SECRETS_DIR` and the JSON files the app read from it, since v9 sets up the app's configuration itself. `studioctl app upgrade v9` removes the call. ([#19775](https://github.com/Altinn/altinn-studio/issues/19775))
- Breaking: `ISecretsClient` and `AddAzureKeyVaultAsConfigProvider()` are removed, so declare shared secrets in `deployment/app.yaml` and read the secret `Section--Key` as `configuration["Section:Key"]`. `studioctl app upgrade v9` rewrites the calls it can, and lists the rest. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Breaking: Local runs no longer read `App/secrets.json`. Move development secrets to .NET user secrets or `appsettings.Local.json`. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))
- Breaking: The platform proxy supplies the subscription key and platform access token ([#21765](https://github.com/Altinn/altinn-studio/issues/21765))
  - remove `PlatformSettings.SubscriptionKey`, `IAccessTokenGenerator`, `platformAccessToken` arguments and the `PlatformAccessToken` header
  - `studioctl app upgrade v9` removes obsolete settings and recognized subscription key header assignments, then flags remaining uses
- Breaking: `JWTCookieAuthentication` is no longer part of the libraries. Remove `AddJwtCookie` registrations and read the caller and its token through `IAuthenticationContext.Current` and `Current.Token`. ([#22656](https://github.com/Altinn/altinn-studio/pull/22656))
- Breaking: `Altinn.App.Api.Infrastructure.Health.HealthCheck` is removed, with the always healthy check `default_health_check` it registered. `/health` passes without it. ([#22655](https://github.com/Altinn/altinn-studio/pull/22655))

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
- Build warning `ALTINNAPP0807` for app code that reads the user from the HTTP context, such as `HttpContext.User` or the `Authorization` header, outside controllers, filters, middleware and top-level statements in `Program.cs`. Use `IAuthenticationContext.Current` instead. ([ALTINNAPP0807](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0807/), [#22435](https://github.com/Altinn/altinn-studio/issues/22435))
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
- Breaking: A task that signs a data model bound to it fails the build with `ALTINNAPP1033` if the model sets `appLogic.shadowFields.prefix`. Move throwaway data to a separate data model the task does not sign, and remove `appLogic.shadowFields`. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- Breaking: In workflow callbacks, replace HTTP user lookups with `IAuthenticationContext.Current` (`ALTINNAPP0805`) and handle `Authenticated.App` when checking the caller's identity (`ALTINNAPP0806`). `studioctl app upgrade v9` rewrites common user ID lookups. ([ALTINNAPP0805](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0805/), [ALTINNAPP0806](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0806/), [#22435](https://github.com/Altinn/altinn-studio/issues/22435))
- Breaking: A task that signs its own form data no longer accepts the `SigningActions` sign button or `sign` through `POST .../actions` (`409 SignBySubmitting`). Sign and submit with an `ActionButton` with the action `sign` instead. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- Breaking: `GetCleanAccessor()` and validators using `ShouldRunAfterRemovingHiddenData` omit hidden repeating group rows marked for removal and unchecked `Checkboxes` rows with a `checked` binding ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22502](https://github.com/Altinn/altinn-studio/issues/22502))
  - report issues using cleaned row indexes
  - map paths with `ToOriginalField` and read original values through `GetOriginalAccessor()`
- Breaking: Expression validation and validators using `ShouldRunAfterRemovingHiddenData` now check values kept by `removeWhenHidden: false`. Make those values valid or remove the setting to prevent blocked submissions. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22555](https://github.com/Altinn/altinn-studio/pull/22555))
- For validators using cleaned data, the app maps `Field` and `RowIndexes` back to the original rows. For unknown components, mismatched index counts or rows it cannot map, it clears `ComponentId` and `RowIndexes` but keeps `Field`. ([#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: `IInstanceDataAccessor` has `TranslateTextKey`, which translates a text with its variables read from the accessor's data. Classes that implement the interface must add it and return `ICleanInstanceDataAccessor` from the parameterless `GetCleanAccessor()`. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458), [#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- A validation issue with `customTextKey` and no `description` gets a `description` whose data model variables are read in the issue's data element and row. ([#22502](https://github.com/Altinn/altinn-studio/issues/22502))
- Breaking: Validation fails with status 500 when a validator returns an issue with `Field` but no `DataElementId`, `RowIndexes` but no `ComponentId`, or a `DataElementId` not in the instance. `IFormDataValidator` and `IDataElementValidator` supply missing `DataElementId` values automatically. ([ALTINNAPP1100](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1100/), [#22266](https://github.com/Altinn/altinn-studio/pull/22266), [#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Breaking: `IValidationService.ValidateInstanceAtTask` and `ValidateIncrementalFormData` no longer take a `language` argument. Validators run, and issues are translated, in the `Language` of the data accessor. `studioctl app upgrade v9` removes the argument from supported calls and flags custom implementations. ([#22542](https://github.com/Altinn/altinn-studio/pull/22542))
- Breaking: The `TooFewDataElementsOfType` and `TooManyDataElementsOfType` validation issues no longer have the data type in `field`. It is in `customTextParameters.dataType`. ([#22266](https://github.com/Altinn/altinn-studio/pull/22266))
- Breaking: Update the workflow engine to support collection event streams or requests can time out. Requests to create instances, advance processes or resume failed tasks now return as soon as work finishes. ([#21977](https://github.com/Altinn/altinn-studio/pull/21977))
- Build check `ALTINNAPP0002` reports invalid JSON anywhere in `config/applicationmetadata.json`, such as the number `01` or text after the last `}`, which the app cannot start with. ([#22392](https://github.com/Altinn/altinn-studio/pull/22392))
- Breaking: Service task steps fail if Storage cannot save `callerResult`, even when no data changes. Update Storage and localtest to support these saves and let retries check whether an earlier save succeeded. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177), [#22336](https://github.com/Altinn/altinn-studio/pull/22336))
- Breaking: Service task steps now require the service owner's identity to save their result, even if a custom token has write permission. Remove conflicting `OverrideAuthenticationMethod` calls. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177))
- Instance creation now limits each step to 20 seconds per attempt and 30 seconds of retries. An initial service task keeps its own limits. ([#22145](https://github.com/Altinn/altinn-studio/issues/22145))
- When a handler fails in a process hook step, the step's error message now starts with the handler's class name. A handler that read a missing or changed data element still gives the read error, without the name. ([#22575](https://github.com/Altinn/altinn-studio/pull/22575))

### Fixed

- Confirming a payment too early returns HTTP 409 with `PaymentNotCompleted` and no longer leaves the form stuck. Full validation checks the stored status, while refreshing it with `GET /payment` can require both read and write access. ([#22563](https://github.com/Altinn/altinn-studio/pull/22563))
- If instance creation fails before the instance is ready for use, the app tries to delete the instance when the caller has the `delete` right. `recommendedAction: retryInstanceCreation` confirms that it is deleted. ([#22145](https://github.com/Altinn/altinn-studio/issues/22145))
- Notification orders
  - SMS defaults to `SendingTimePolicy.Daytime`. Allow overnight delivery with `allowSendingAfterWorkHours: true` at instantiation or `SendingTimePolicy.Anytime` through `INotificationOrderClient` ([#22522](https://github.com/Altinn/altinn-studio/issues/22522))
  - `INotificationOrderClient` treats an omitted `RequestedSendTime` or a local or UTC time up to one minute ahead as “send now”, subject to policy ([#22527](https://github.com/Altinn/altinn-studio/issues/22527))
- Removing hidden data at the end of a task no longer deletes the wrong repeating group rows when a group has more than 10 rows and the app runs without ICU, such as on Alpine without `icu-libs`. ([#22505](https://github.com/Altinn/altinn-studio/pull/22505))
- Deleting a data model, also through `DELETE .../data/{id}`, leaves the data values and presentation texts it feeds, as in v8. Earlier v9 previews cleared them. ([#22189](https://github.com/Altinn/altinn-studio/pull/22189))
- With `RemoveHiddenData` or `ValidateWithoutHiddenData`, XSD validation checks a copy without hidden data. It can still report errors such as a missing element the XSD requires, `0` in a hidden number field or invalid data kept by `removeWhenHidden: false`. ([Altinn/app-lib-dotnet#1913](https://github.com/Altinn/app-lib-dotnet/issues/1913))
- After a rejected submit, validators with `NoIncrementalValidation` no longer run again after every save. Their errors stay until the next submit, with a text that says they are only checked again on submit. ([#21338](https://github.com/Altinn/altinn-studio/issues/21338))
- Checkboxes that create rows in a repeating group stay checked while another field in a row has a value the data model cannot store, such as a half-typed number. ([Altinn/app-frontend-react#4428](https://github.com/Altinn/app-frontend-react/issues/4428))
- Build checks accept comments in `config/applicationmetadata.json` and in a UI folder's `Settings.json`, as the app does. A comment gave the warning `ALTINNAPP0002` and stopped the other checks of the file. ([#22392](https://github.com/Altinn/altinn-studio/pull/22392))
- Workflow callbacks, notification condition checks and Nets payment webhooks no longer fail immediately after callback code rotation in apps with multiple replicas. ([#21872](https://github.com/Altinn/altinn-studio/issues/21872))
- In local runs, service owner calls use the app owner's organization number from the CDN, falling back to Digdir's for `ttd` or failed lookups. Update localtest with `studioctl env down` and `studioctl env up`. ([#22366](https://github.com/Altinn/altinn-studio/pull/22366))
- Signing no longer fails in a task with `uniqueFromSignaturesInDataTypes` when a signature data type it names has `actionRequiredToRead`. ([#22200](https://github.com/Altinn/altinn-studio/pull/22200))
- The signature hash check no longer fails for the archived data of a task whose `dataTypesToSign` names form data bound to the task itself. Signing removes row IDs and applies configured cleanup even if validation blocks submission. ([#22095](https://github.com/Altinn/altinn-studio/issues/22095))
- After a lost response, retries skip the handler when the engine flags an unsettled attempt and Storage confirms the save. Retained step IDs prevent duplicate next steps. ([#22177](https://github.com/Altinn/altinn-studio/pull/22177), [#22336](https://github.com/Altinn/altinn-studio/pull/22336))
- If another attempt replaces or deletes a file or model, the workflow follows the matching save even after a handled read error. Without a matching save, the workflow retries when content is missing and fails permanently on a version mismatch. ([#22339](https://github.com/Altinn/altinn-studio/pull/22339))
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
- Breaking: `IEmailNotificationClient`, `ISmsNotificationClient` and their models, such as `EmailNotification` and `SmsNotification`, are removed, so use `INotificationOrderClient` instead. `studioctl app upgrade v9` rewrites most uses and flags the rest. ([notifications documentation](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/notifications/), [Altinn/altinn-notifications#1483](https://github.com/Altinn/altinn-notifications/issues/1483))
- Breaking: `RowRemovalOption` is removed, and removing hidden rows shifts later row indexes. `studioctl app upgrade v9` removes it from supported calls to `LayoutEvaluator.RemoveHiddenData`, `GetCleanAccessor`, `IFormDataWrapper.RemoveField` and `LayoutEvaluatorState.RemoveDataField`. ([#22458](https://github.com/Altinn/altinn-studio/pull/22458))

## [9.0.0-preview.17] - 2026-12-03

### Added

- Repeating group rows show an icon for their most severe validation message. The icon lists the row's messages, each leading to its field, and messages for fields editable in the table also appear below the row. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853), [#19946](https://github.com/Altinn/altinn-studio/issues/19946))
- `Authenticated.App.OnBehalfOf` tells code that runs in a process hook or service task who started the work: a user, a system user or a service owner. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))

### Changed

- Repeating group rows with errors keep their configured edit-button text. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853))
- Validations on the data object of a repeating group row, such as `Pets[2]`, now show on that row and in the error summary, and can block **Next** and saving the row depending on validation settings. ([#19853](https://github.com/Altinn/altinn-studio/issues/19853))
- Breaking: the app no longer starts if an `IServiceTask` has a built-in task's type, such as `signing` or `pdf`, or an `IProcessTask` has a built-in service task's type. Give the task its own type and use it in `process.bpmn`. ([#20919](https://github.com/Altinn/altinn-studio/issues/20919))
- Breaking: A workflow that an earlier v9 preview queued fails at its next step after the upgrade, also when resumed. To finish it, resume it on the previous version. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- Breaking: An app on this version runs locally only against an updated localtest. Run `studioctl env down` and `studioctl env up` to update it. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- Breaking: A Maskinporten token for an organization, without the service owner scope or a system user, cannot create instances or move the process, as it could in v8. Use a system user. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))

### Fixed

- Submitting no longer fails without a visible message when a validator reports an error on a field with neither `dataElementId` nor `componentId`. The error is shown in the error report. ([#22250](https://github.com/Altinn/altinn-studio/pull/22250))
- When Storage cannot serve the captured file version, a workflow step can read the current file only if its version ID matches. A different version causes a conflict and the read fails if the file is missing. ([#22233](https://github.com/Altinn/altinn-studio/pull/22233))
- `UserProfile` prefill fills its fields again when a task starts, and when a process hook calls `IPrefill.PrefillDataModel`. ([#22251](https://github.com/Altinn/altinn-studio/pull/22251))
- The receipt page no longer stays blank with placeholder fields when every data type in the app, including the data model, has `autoDeleteOnProcessEnd`. It shows the receipt without attachments. ([#21999](https://github.com/Altinn/altinn-studio/pull/21999))

### Security

- Breaking: `process/next` now requires permission to complete the task, such as `write` or `sign`, even when callers specify `read` or a custom action. A configured `reject` action still requires only `reject`. ([#22220](https://github.com/Altinn/altinn-studio/pull/22220))

## [9.0.0-preview.16] - 2026-11-30

### Added

- Build check `ALTINNAPP0704` reports an unused process task method named after an `IProcessTask` member that it does not implement, such as `DefineStart(PipelineBuilder.ServiceTask pipeline)`, which would never run. ([ALTINNAPP0704](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0704/), [#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- A unit test that builds a `StageContext` can set its `ExecutionReferenceTime`. ([#22150](https://github.com/Altinn/altinn-studio/issues/22150))
- `GET .../pdf/preview?dataElementId=` previews one subform without `taskId` when exactly one subform PDF service task matches the subform's data type. Supply `taskId` when several match. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))

### Changed

- Breaking: Finish active service tasks before upgrading or later stages, including the final stage, can run twice. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- Breaking: A service task composes `Stage` and `ExternalStage` calls on `PipelineBuilder.ServiceTask` in `DefineExecute`, which returns `void`. Rerun `studioctl app upgrade v9` and check that `Stage` callbacks return `Task<ServiceTaskResult>` for service tasks and `Task<StageResult>` for lifecycle stages. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#egendefinerte-systemoppgaver-trenger-ny-form-og-nye-svarverdier), [#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Replace `pipeline.Finally(Execute)` with `pipeline.Stage(Execute)` and `ServiceTaskResult.Success()` with `ServiceTaskResult.Completed()` to continue normally. Use `ServiceTaskResult.EndTask(action)` to skip remaining stages and select the next flow. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Create results through `ServiceTaskResult`, `ServiceTaskReplyResult` or `StageResult` factories ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
  - store results as those base types
  - replace `SuccessfulServiceTaskResult` checks with `CompletedServiceTaskResult` or `EndedServiceTaskResult`
  - pattern-match failures to access the read-only `Kind` and `ErrorMessage` properties
- Breaking: Apps can no longer derive from `HandlerResult` or create `SuccessfulHandlerResult` and `FailedHandlerResult` themselves. Use `HandlerResult.Success()`, `FailedRetryable` or `FailedPermanent`, store results as `HandlerResult` and match `FailedHandlerResult` to read `Kind` and `ErrorMessage`. ([#22131](https://github.com/Altinn/altinn-studio/pull/22131))
- Breaking: `ExternalStage(send, onReply, timeout, onTimeout)` replaces mailbox handles, `HandleReplies` and `ConcludeOnReplies`. The send gets a `ReplyAddress` and reply handlers return `ServiceTaskReplyResult`. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: Set `ExternalStage` timeouts above zero and at most 21 days (seven by default) or startup fails. Without `onTimeout`, the step fails when the reply address closes before replies are handled. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: `DefineStart`, `DefineEnd` and `DefineAbandon` take a `PipelineBuilder.Lifecycle` and return `void`, and `Build()` is removed. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Breaking: `IServiceTaskReplyForwarder.ForwardReply` renames the `mailboxId` parameter to `replyAddressId`. `ServiceTaskReplyForwardException.MailboxId` is renamed `ReplyAddressId`, and `ServiceTaskReplyForwardOutcome.MailboxFull` is renamed `TooManyReplies`. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))
- Each stage of a service task runs in a workflow of its own, listed as `Service task stage` after the first in the workflow engine and Studio's admin panel. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- A Fiks Arkiv task fails after one day without a receipt from the archive, and Fiks IO keeps its message for the archive for one day. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))

### Fixed

- The app's OpenAPI description gives the `type` of a task's `userActions` as `ProcessAction` or `ServerAction`, as the app sends it, instead of a number. Regenerate clients built from it. ([#22168](https://github.com/Altinn/altinn-studio/pull/22168))
- Deleting a row in a repeating group deletes the attachments uploaded in that row and its nested rows, instead of leaving them in the instance. ([#22139](https://github.com/Altinn/altinn-studio/pull/22139))
- Deleting an attachment while the form is being saved no longer fails with an error message. ([#22139](https://github.com/Altinn/altinn-studio/pull/22139))
- Apps running against LocalTest no longer log `Not able to generate access token` on every call to Register, Profile and other platform services. ([#22165](https://github.com/Altinn/altinn-studio/pull/22165))
- PDFs of forms with large repeating groups are generated faster. A form with 936 rows of radio buttons and date pickers took 11 seconds to become a PDF, and now takes 5. ([#22148](https://github.com/Altinn/altinn-studio/pull/22148))
- A process transition no longer stays in `processing` when the workflow engine runs a step again after that step deleted or replaced a file. The retry can finish if Storage retains the original version. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))
- A task no longer stalls when a redeploy adds a stage after the current one. ([#22101](https://github.com/Altinn/altinn-studio/pull/22101))
- A retried eFormidling shipment is no longer sent without an attachment that failed to upload. When the app resumes a shipment, it skips only files already uploaded and fails the task if another upload fails. ([#21909](https://github.com/Altinn/altinn-studio/issues/21909))
- A 403 from Storage when a process step's changes are saved is now logged with the service owner permissions to check in `config/authorization/policy.xml`. The step still retries, so deploying a fixed policy lets the process continue. ([#21739](https://github.com/Altinn/altinn-studio/pull/21739))

### Removed

- Build checks `ALTINNAPP0702` and `ALTINNAPP0703` no longer apply. Use `ExternalStage` to pair send and reply handlers. ([#22104](https://github.com/Altinn/altinn-studio/pull/22104))

## [9.0.0-preview.15] - 2026-11-25

### Added

- Data processors, process hooks and service tasks can replace a form's whole data model with `await dataMutator.ReplaceFormData(element, model)`. The model is not copied: later reads and data processors get it, and changes to it are saved. ([#22029](https://github.com/Altinn/altinn-studio/pull/22029))
- `PlatformFrontendSettings:Development` set to `true` turns on the app frontend's developer tools, layout checks and error details, so set it only where developers test. Without it, TT02 and LocalTest still show them. ([#21860](https://github.com/Altinn/altinn-studio/pull/21860))
- Apps can confirm an instance as complete for the service owner when the process ends: set `"onProcessEnd": { "confirm": true }` in `applicationmetadata.json`. The app owner needs the `complete` action, which the app template's policy grants. ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- In Development and Staging, add `?frontendVersion=` to an app's address, such as `?frontendVersion=9.0.0-preview.10`, to run the app with that published app frontend version, or choose it under "Frontend versjon" in the app's dev tools where available. Production ignores it. ([#21397](https://github.com/Altinn/altinn-studio/issues/21397))

### Changed

- Breaking: The eFormidling and Fiks Arkiv tasks no longer confirm the instance as complete for the service owner, and the Fiks Arkiv setting `successHandling.markInstanceComplete` is removed. Set `"onProcessEnd": { "confirm": true }` in `applicationmetadata.json` to confirm at process end in all environments. ([Confirmation at process end](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/confirm-on-process-end/), [#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- An app with Fiks Arkiv no longer requests a service owner token at startup. Rejected Maskinporten credentials no longer stop the app from starting, but they fail the first request that needs the token. ([#21718](https://github.com/Altinn/altinn-studio/pull/21718))
- Breaking: Changing tasks leaves locks unchanged. Tasks listed in `taskIds` can write even to locked data, while `DataElement.Locked` controls writes if the list is absent or empty. ([#22099](https://github.com/Altinn/altinn-studio/pull/22099), [#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- Breaking: A process transition that has not passed its `LockTaskData` or `UnlockTaskData` step when the app is upgraded fails at that step, also when resumed. To finish it, resume it on the previous version. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- After a rollback to v8, data of tasks that ended under v9 is not locked, and v8 accepts changes to it from a later task's form unless `AppSettings:EnforceDataTypeTaskId` is on. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))
- On phones and tablets, List shows each row's columns stacked in one cell, also when read-only and in Summary2, instead of a table that is cut off. `tableHeadersMobile` chooses which columns it shows. Sorting controls remain in the desktop view. ([#22000](https://github.com/Altinn/altinn-studio/pull/22000))

### Fixed

- An instance that v8 left in a failed service task runs that task again on `process/next` or `process/resume` after the upgrade, unless an allowed `reject` abandons it. The task starts again, so its start hooks run a second time. ([v9 upgrade guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/upgrade/), [#20991](https://github.com/Altinn/altinn-studio/issues/20991))
- When a workflow callback reaches a v8 pod during rollout, the engine retries until a v9 pod answers. After a rollback to v8, redeploying v9 within the step's retry budget (one day by default) lets those transitions continue. ([#21866](https://github.com/Altinn/altinn-studio/issues/21866))
- Data elements that Storage has marked as deleted but not yet removed are no longer included in eFormidling shipments. ([#22060](https://github.com/Altinn/altinn-studio/pull/22060))
- A workflow step no longer gets a conflict when the retry signs the state differently or only the labels change. The retry joins the workflow its first attempt enqueued. ([#21609](https://github.com/Altinn/altinn-studio/pull/21609))
- Typing an invalid or unfinished date, such as `32.13.2026` or `12.12`, into a `Datepicker` bound to a `DateTime` field shows an invalid date message instead of crashing the form. ([Altinn/app-frontend-react#4180](https://github.com/Altinn/app-frontend-react/issues/4180))

### Removed

- Breaking: `IProcessTaskDataLocker` is removed, as the app no longer locks a task's data. Use `taskIds` on the data type to control which tasks can change it. ([#22100](https://github.com/Altinn/altinn-studio/pull/22100))

## [9.0.0-preview.14] - 2026-11-20

### Changed

- Breaking: “Back to summary” and “Back to page” now follow “Next” validation by default. Set `validateOnBackToSummary` to `{ "page": "current", "show": [] }` at the same or a more specific level to skip return validation. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#returknapper-følger-valideringen-for-neste), [Altinn/app-frontend-react#1862](https://github.com/Altinn/app-frontend-react/issues/1862))
- Breaking: Clearing a non-nullable number or Boolean restores its initializer or defaults to `0` or `false`. Check initializers affected by hidden data removal or `IFormDataWrapper.Set`. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Rows a calculation writes into a list of objects merge by `altinnRowId` for nonempty GUIDs, otherwise by position. A list with duplicate row ids, or ids on only some rows, is logged as an error and not written. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Expressions read text with spaces around a number, such as `" 12 "`, as that number, in the form and on the server. A comma is still not a decimal separator, and the error now says so. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
- Breaking: Expressions on the server read text as a boolean only when it is `true` or `false` in lowercase, or `1` or `0`, as the form does. ([#22001](https://github.com/Altinn/altinn-studio/pull/22001))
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

- Breaking: Build check `ALTINNAPP1030` reports an exclusive gateway that routes on `gatewayAction` right after a `pdf`, `subformPdf` or `eFormidling` task. These tasks return no action, so put the gateway before the service task if routing depends on the preceding action. ([ALTINNAPP1030](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1030/), [#21997](https://github.com/Altinn/altinn-studio/pull/21997))
- Data processors, process hooks, service tasks and `IInstantiationProcessor` can set and remove keys in `Instance.DataValues` and `Instance.PresentationTexts` on the `IInstanceDataMutator` they get. Changing a key that `dataFields` or `presentationFields` derives fails the save. ([#22009](https://github.com/Altinn/altinn-studio/pull/22009))
- Calculations can set objects and lists. Objects retain unspecified properties, list rows match by position and keep `altinnRowId` unless the result supplies one, and shorter lists remove trailing rows. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928), [Altinn/app-lib-dotnet#1821](https://github.com/Altinn/app-lib-dotnet/pull/1821))
- New instances store calculated values before users open the form. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))

### Changed

- Breaking: `calculations` in `models/<dataType>.calculation.json` is now a list of `{"field": ..., "expression": ...}` items, run in list order. An app with a file in the old object format does not start; the message says to run `studioctl app upgrade v9`. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928), [Altinn/app-lib-dotnet#1821](https://github.com/Altinn/app-lib-dotnet/pull/1821))

### Fixed

- Calling Altinn APIs, such as another app, as the service owner with `UseMaskinportenAltinnAuthorization` or `IMaskinportenClient.GetAltinnExchangedToken` now works against localtest without Maskinporten credentials for requests specifying only scopes. ([#21962](https://github.com/Altinn/altinn-studio/pull/21962))

### Removed

- Breaking: `IAppResources.GetCalculationConfiguration` is removed. Use `IAppResources.GetCalculationConfig`, which returns the parsed calculations, or null when the configuration file is missing. ([#21928](https://github.com/Altinn/altinn-studio/pull/21928))

## [9.0.0-preview.12] - 2026-11-17

### Added

- New setting `hideOptionalIndicator` in `Settings.json` hides the "Valgfritt" (optional) marking on fields, either for the whole app or per task. A component's own `labelSettings.optionalIndicator` overrides it. ([#21758](https://github.com/Altinn/altinn-studio/issues/21758))
- List tables can configure column widths using `tableColumns`. ([#21815](https://github.com/Altinn/altinn-studio/pull/21815))
- System users can use an app whose `policy.xml` requires authentication level 4 when the policy lowers the requirement for system users with the `urn:altinn:minimum-authenticationlevel-systemuser` obligation. ([Altinn/app-lib-dotnet#1855](https://github.com/Altinn/app-lib-dotnet/issues/1855))

### Changed

- Breaking: Async methods, local functions and lambdas in the app that return `void` now fail the build with error `ALTINNAPP0502`, except event handlers taking `object` and `EventArgs` or a subclass. Return `Task` and await it instead. ([ALTINNAPP0502](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0502/), [#19788](https://github.com/Altinn/altinn-studio/issues/19788))
- Breaking: In v9, explicit validation on NavigationButtons, NavigationBar and CustomButton actions configured in layouts takes precedence over inherited settings. Remove forward rules to inherit defaults, but keep backward rules to validate when going back. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#navigasjonskomponenter-bruker-egne-valideringsinnstillinger), [#21845](https://github.com/Altinn/altinn-studio/pull/21845), [#21848](https://github.com/Altinn/altinn-studio/pull/21848))
- Breaking: Inherited `init`-only properties or recursion through base classes can force all models to use reflection. Change the model or, under `TreatWarningsAsErrors`, add `CS8785` and `AD0001` to `WarningsNotAsErrors`. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- Breaking: The app libraries are built with the stable .NET 11 release. Install .NET SDK 11.0.100 or a later 11.0 SDK as new apps pin it in `global.json` and no longer allow prerelease SDKs. ([#21863](https://github.com/Altinn/altinn-studio/pull/21863))

### Fixed

- Attachments in `AttachmentList` no longer show as plain text until the page is reloaded after the user changes a field or a `CustomButton` runs a server action. Files the action adds, such as a generated PDF, can be opened too. ([#17706](https://github.com/Altinn/altinn-studio/issues/17706))
- Backend expressions can now read inherited properties on derived data model classes. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- A data model class that contains itself or that has an `init`-only property now disables generated wrappers. The build warns with `CS8785` and `AD0001`, which still fail a build that treats warnings as errors. ([#21923](https://github.com/Altinn/altinn-studio/pull/21923))
- A field's custom `errorMessage` from the data model's JSON schema is shown for schema validation errors when its definition is reached through a nested `$ref`, instead of the standard message. ([Altinn/app-frontend-react#4389](https://github.com/Altinn/app-frontend-react/issues/4389))
- Uploading a `.7z` file that Windows reports as `application/x-compressed` no longer fails with a content type mismatch when the data type allows `application/x-compressed`. ([Altinn/app-lib-dotnet#1905](https://github.com/Altinn/app-lib-dotnet/pull/1905))
- Copying an instance with `copyInstanceSettings.includeAttachments` no longer fails when the data model has an indexer or a read-only property. It skips indexers, leaves read-only strings unchanged and updates attachment IDs in nested lists. ([Altinn/app-lib-dotnet#1895](https://github.com/Altinn/app-lib-dotnet/pull/1895))
- App JSON files containing comments or trailing commas no longer cause startup, expression evaluation, or resource loading to fail. ([#21846](https://github.com/Altinn/altinn-studio/pull/21846))
- Task-level `navigationTitle`, `hideAppNameInPdf`, and `validationOnNavigation` settings in `Settings.json` now take effect. ([#21825](https://github.com/Altinn/altinn-studio/pull/21825))
- Navigation groups configured with `expandedByDefault: true` now start expanded, including inactive groups. ([#21825](https://github.com/Altinn/altinn-studio/pull/21825))
- Navigation validation settings now accept `show: ["Invalid"]` at app and task scope without errors. ([#21825](https://github.com/Altinn/altinn-studio/pull/21825))
- List tables with many text cells render faster, including read-only tables. ([#21814](https://github.com/Altinn/altinn-studio/pull/21814))
- Forms with many Datepicker components render and respond faster while their calendars are closed. ([#21813](https://github.com/Altinn/altinn-studio/pull/21813))
- A signee's SMS or email notification in `CommunicationConfig.Notification` without a `MobileNumber` or `EmailAddress` now goes to their registered contact details. Persons configured with `Sms` now get an SMS, which the service owner pays for. ([#21391](https://github.com/Altinn/altinn-studio/pull/21391))
- In delegated signing, an organization that a person signed for no longer keeps the task's delegated read, sign or `AdditionalActionsToDelegate` rights after it ends. Rights left on tasks that already ended are not removed. ([#21399](https://github.com/Altinn/altinn-studio/pull/21399))

## [9.0.0-preview.10] - 2026-11-09

### Added

- Breaking: Supply `StepId` and `WorkflowId` as `Guid` values when constructing process hook contexts. `StepId` stays the same when the hook is retried, so use it as an idempotency key with a distinct name per external call. ([#21715](https://github.com/Altinn/altinn-studio/pull/21715))

### Changed

- Breaking: Avoid `move`, `copy` and paths starting with `#` in data patches to prevent `400` responses. Update checks for the `detail` text of failed `test` operations. ([#21762](https://github.com/Altinn/altinn-studio/pull/21762))
- A process transition saves the task it moves to before that task starts, so task-start hooks and stages run in the new task. If startup fails, the instance stays in that task until you retry with `process/resume`. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- Breaking: Finish active transitions before upgrading. Pending `MutateProcessState` steps will fail. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- `process/next` and `process/resume` answer `202 Accepted` when a start stage of the task being entered defers, as they do for a deferring service task, instead of holding the request until the stage completes. ([#21622](https://github.com/Altinn/altinn-studio/pull/21622))
- Apps use the font Inter instead of Altinn-DIN, like Designsystemet, also in PDFs. Inter is wider, so check that labels and values in narrow columns still fit. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))
- Build check `ALTINNAPP1017` reports each `taskIds` entry that names no task. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Breaking: a data type in `applicationmetadata.json` is bound to tasks with `taskIds`, so it can belong to several tasks; `taskId` is no longer read. `studioctl app upgrade v9` rewrites it, and build checks `ALTINNAPP0603` and `ALTINNAPP0604` report any that remain. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Breaking: For task-bound data types, list every writing task in `taskIds`, including writes through hooks, service tasks and `IDataClient`. After process end, Storage permits only `autoDeleteOnProcessEnd` deletions. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Forms are about 100px wider on screens 1200px and wider, so fields have more room and labels wrap less. A form also no longer gets narrower as the window is widened past 1200px. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))

### Fixed

- Fixed a loading screen that could stay visible after a task transition finished if the destination task opened while the transition was still in progress. ([#21696](https://github.com/Altinn/altinn-studio/pull/21696))
- When switching submissions or languages without reloading the app frontend, payment pages now load the corresponding payment and order details. Switching tasks refreshes payment details. ([#21683](https://github.com/Altinn/altinn-studio/pull/21683))
- Payment status now refreshes after a successful payment that does not redirect to an external payment page. ([#21683](https://github.com/Altinn/altinn-studio/pull/21683))
- The app's OpenAPI document at `/{org}/{app}/v1/customOpenapi.json` no longer fails with a server error when a data type, such as `ref-data-as-pdf`, is not bound to a task. ([#21434](https://github.com/Altinn/altinn-studio/pull/21434))
- Read-only fields that are required, such as calculated sums, no longer show the "Må fylles ut" tag, since the user cannot fill them in. ([#21565](https://github.com/Altinn/altinn-studio/issues/21565))

### Removed

- Breaking: Replace `GET .../data/{dataGuid}/validate` with `GET .../instances/{instanceOwnerPartyId}/{instanceGuid}/validate`, which validates only the current task. For one element, filter the returned issues by `dataElementId`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#vi-har-fjernet-datadataguidvalidate), [#21783](https://github.com/Altinn/altinn-studio/pull/21783))
- Breaking: Remove checks for `DataElementValidatedAtWrongTask` and `Altinn.App.Core.Models.Validation.ValidationException`. ([#21783](https://github.com/Altinn/altinn-studio/pull/21783))
- Breaking: `studioctl app upgrade v9` removes `AppSettings.EnforceDataTypeTaskId` because writes to task-bound data types are always restricted to the listed tasks. Bind a data type your app writes in several tasks to each of them with `taskIds`. ([#21464](https://github.com/Altinn/altinn-studio/pull/21464))

## [9.0.0-preview.9] - 2026-10-28

### Added

- Pipeline steps are named after the method they run, for Studio's admin panel: a lifecycle stage or service task step composed from `StoreReceipt` shows as "Store receipt". Lambdas and a service task's own `Execute` provide no name. ([#21580](https://github.com/Altinn/altinn-studio/pull/21580))
- `workflow.firstFailedAt` shows when the current step's consecutive failures began. ([#21380](https://github.com/Altinn/altinn-studio/issues/21380))
- PDF preview in the app developer tools can now show a PDF or subform PDF service task before the instance reaches it, including individual subforms. `GET .../pdf/preview` accepts optional `taskId` and `language`; subform PDF service tasks require `dataElementId`. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- `GET .../pdf/preview` now appears in the app's OpenAPI documentation for integrations that use the API directly. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Build checks compare the data types `process.bpmn` uses with `applicationmetadata.json` ([#21024](https://github.com/Altinn/altinn-studio/pull/21024))
  - `ALTINNAPP1013`–`ALTINNAPP1015` (errors): missing data types, such as `ref-data-as-pdf`, or types unable to hold what the task stores
  - `ALTINNAPP1016`–`ALTINNAPP1019` warn about ownership, unknown tasks and ignored IDs
- Breaking: Build checks report task configuration in `process.bpmn` that the app rejects or ignores ([#21025](https://github.com/Altinn/altinn-studio/pull/21025))
  - `ALTINNAPP1020` (error): a required setting that is missing, empty or invalid
  - `ALTINNAPP1021`–`ALTINNAPP1022` (warnings): misspelled elements and `env` attributes the app cannot use
- Breaking: Build checks `ALTINNAPP1004`–`ALTINNAPP1012` and `ALTINNAPP1023` reject invalid flows in `process.bpmn`, such as missing targets and conditions on default flows. Gateway loops and unlisted gateway defaults produce warnings. ([#21023](https://github.com/Altinn/altinn-studio/pull/21023), [#21105](https://github.com/Altinn/altinn-studio/pull/21105))
- Validators can set `ComponentId`, `DataElementId` and `RowIndexes` (outermost first) on a `ValidationIssue` to show it beside one component in a specific repeating group row, even when the issue has no `Field`. Required-field errors appear only on the relevant component. ([#21286](https://github.com/Altinn/altinn-studio/pull/21286))
- Breaking: Builds fail with `ALTINNAPP0902` when `autoDeleteOnProcessEnd` is true and `preventInstanceDeletionForDays` is positive. Disable automatic deletion or remove the retention period in `applicationmetadata.json`. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- `IOnProcessEndedHandler` runs your code after the ended process is saved, before data marked `autoDeleteOnProcessEnd` is deleted and the instance is released. It can read and change instance data, so make retries idempotent. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- `copyInstanceSettings` in `applicationmetadata.json` can copy the due date, data values and presentation texts of the source instance with `includeDueBefore`, `includedDataValues` and `includedPresentationTexts`. `copy.sourceInstanceId` identifies the immediate source unless `includedDataValues` preserves its existing value. ([#20862](https://github.com/Altinn/altinn-studio/issues/20862), [Altinn/app-lib-dotnet#1882](https://github.com/Altinn/app-lib-dotnet/pull/1882))
- Custom process tasks can split the work they do when a task starts, ends or is abandoned into stages with `IProcessTask.DefineStart`, `DefineEnd` and `DefineAbandon`. Each stage is saved and retried on its own, and can defer or fail permanently. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))

### Changed

- The signing task now revokes delegated rights and stores the signing PDF in separate steps. If revocation fails, PDF storage still proceeds. ([#21568](https://github.com/Altinn/altinn-studio/pull/21568))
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
- Breaking: a `subformPdf` task names the subform's UI folder in `<altinn:subformUiFolder>` instead of `subformComponentId` and `subformDataTypeId`, which now trigger `ALTINNAPP0602`. `studioctl app upgrade v9` updates the task configuration, and PDFs carry `subformUiFolder` metadata instead of `subformComponentId`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#pdf-av-underskjema-bruker-ui-mappen-til-underskjemaet), [#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- Breaking: `SubformPdfContext.ComponentId` is replaced by `UiFolder`. A custom `IPdfService` must render a subform entry at the task's URL with the `subformUiFolder` and `subformDataElementId` query parameters, instead of under the Subform component's path. ([#17467](https://github.com/Altinn/altinn-studio/issues/17467))
- End users with `write` can now retry a failed service task that your app registers itself, such as your own `IServiceTask`. They previously needed an action named after the task type, which your policy no longer needs to grant. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- Build check `ALTINNAPP0800` no longer asks you to grant the app owner task-specific actions in `config/authorization/policy.xml`, such as `confirm` or `reject`. Keep `read` and `write`, plus `complete` for eFormidling or Fiks Arkiv and `delete` for `autoDeleteOnProcessEnd`. ([#20943](https://github.com/Altinn/altinn-studio/issues/20943))
- Breaking: Combine overlapping `IOnTaskStartingHandler`, `IOnTaskEndingHandler` or `IOnTaskAbandoningHandler` implementations per task and keep one `IOnProcessEndedHandler` per app. Duplicates fail at startup or, for hooks requiring request state, at execution. ([#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Breaking: An app that uses Fiks Arkiv no longer starts when a nonempty `allowedContentTypes` list on the data type for the archive record or the confirmation record leaves out `application/xml`. Add `application/xml` to the list, or remove the list. ([#21415](https://github.com/Altinn/altinn-studio/pull/21415))
- With `RemoveHiddenData` enabled, data annotations validate after hidden values are cleared. Required fields and non-nullable fields reset to defaults can still fail. ([Altinn/app-lib-dotnet#1865](https://github.com/Altinn/app-lib-dotnet/issues/1865))
- XSD validation errors include the XML path of the field that failed, such as `/Skjema/melding/gruppe[2]/felt`, or `/` if unknown. ([Altinn/app-lib-dotnet#1859](https://github.com/Altinn/app-lib-dotnet/pull/1859))
- When a copy validator rejects copying an instance from the inbox, the user sees a page with the message instead of JSON. ([Altinn/app-lib-dotnet#1869](https://github.com/Altinn/app-lib-dotnet/pull/1869))
- Breaking: Forms translate built-in messages but display `ValidationIssue.Description` literally ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
  - use `CustomTextKey` for text resources
  - `studioctl app upgrade v9` moves recognized keys and migrates overrides like `DataElementTooLarge` and `pdfPreviewText` to `validation_errors.*` and `pdf.*`
- Breaking: for clients calling the API directly, `description` on built-in validation issues is now translated when a translation exists, but direct uploads can still return `DataElementTooLarge` in English. Use `code` to tell issues apart. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- Breaking: Handle data API errors ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
  - obsolete `POST .../data?dataType=` returns a validation list (`400`) or problem details (`409`, `413`)
  - `GET`, `PUT` and `DELETE` return `400` problem details if the URL misidentifies the element's data type
  - `studioctl app upgrade v9` removes `JsonObjectInDataResponse`
- Breaking: Handle attachment `PUT` errors ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
  - validation failures, including missing `Content-Disposition` or excessive `Content-Length`, return `400` with `uploadValidationIssues` in `DataPostErrorResponse`
  - oversized bodies detected while reading return `413` with `ProblemDetails`
- When service tasks defer or await replies, `PUT .../process/next` and `POST .../process/resume` return `202 Accepted`. While `workflow.status` is `processing`, poll `GET .../process` because repeating `process/next` returns `409 Conflict`. Investigate `failed` transitions before resuming. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#systemer-som-bruker-api-et-til-appen-får-nye-svar), [#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Breaking: `PUT .../process/next` waits for matching submissions against the same instance version but can return `409` with `retrying` once processing starts. Refresh before retrying `409` responses with `processNextState` set to `instanceChanged` or `concurrentTransition`. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: during `PUT .../process/next`, a direct `IDataClient` call in an `IProcessExclusiveGateway` now acts as the caller, not as the app. Read data through the `IInstanceDataAccessor` that `Filter` gets instead, which reads as the app. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: `PUT .../process/next` now records the `Process.GenerateChangeEvent` and `Process.End` spans in its own trace, not the workflow callback's, even if the transition is not carried out. Do not count `Process.End` spans as completed processes. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: Exclusive gateways check flows at startup ([#21105](https://github.com/Altinn/altinn-studio/pull/21105))
  - remove conditions from the default, taken only when no other flow matches
  - add missing conditions or designate a default unless only one flow exists or `IProcessExclusiveGateway` chooses
- Long text in Paragraph, Alert and Panel components and in field descriptions now wraps at about 70 characters per line, so it is easier to read on wide screens. ([#19944](https://github.com/Altinn/altinn-studio/issues/19944))
- Breaking: Update process hook and service task types ([#21554](https://github.com/Altinn/altinn-studio/pull/21554))
  - `HookResult` is `HandlerResult`, with `SuccessfulHandlerResult` and `FailedHandlerResult`
  - `IOnTaskAbandonHandler` is `IOnTaskAbandoningHandler`, with `OnTaskAbandoningContext`
  - `ServiceTaskSuccessResult`, `ServiceTaskFailedResult` and `ServiceTaskDeferredResult` are `SuccessfulServiceTaskResult`, `FailedServiceTaskResult` and `DeferredServiceTaskResult`
- Breaking: Rename `ServiceTaskContext`, `ServiceTaskAttempt` and `ServiceTaskWait` to `StageContext`, `StageAttempt` and `StageWait`. Drop the `ServiceTask` prefix from `ServiceTaskStageResult`, `ServiceTaskStageExchangeResult` and `ServiceTaskStageAwaitNextReplyResult`. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))
- Breaking: `ServiceTaskPipelineBuilder` is `PipelineBuilder`. A service task's `DefineExecute` still ends it with `Finally` or `ConcludeOnReplies`; a task's `DefineStart`, `DefineEnd` and `DefineAbandon` end it with `Build()`, which refuses a pipeline that opened a mailbox. ([#21538](https://github.com/Altinn/altinn-studio/pull/21538))

### Fixed

- A PDF service task whose UI folder lists no page in `order` no longer times out while generating its PDF. ([#21361](https://github.com/Altinn/altinn-studio/issues/21361))
- Retrying the end of a payment task no longer stores a duplicate receipt. ([#21560](https://github.com/Altinn/altinn-studio/pull/21560))
- Scheduled instantiation notifications are no longer sent when the callback finds the instance deleted or missing. ([Altinn/app-lib-dotnet#1864](https://github.com/Altinn/app-lib-dotnet/issues/1864))
- Apps exporting OpenTelemetry directly to Application Insights now disable trace sampling and trace-based log sampling by default. ([Altinn/app-lib-dotnet#1889](https://github.com/Altinn/app-lib-dotnet/pull/1889))
- Submitting no longer fails when a hidden Map component has drawn geometries and `RemoveHiddenData` is enabled. ([Altinn/app-lib-dotnet#1862](https://github.com/Altinn/app-lib-dotnet/issues/1862))
- Copying an instance with `copyInstanceSettings.includeAttachments`:
  - keeps the tags on its attachments ([Altinn/app-lib-dotnet#1888](https://github.com/Altinn/app-lib-dotnet/pull/1888))
  - shows the attachments of a `FileUpload` in a repeating group in the copy ([Altinn/app-lib-dotnet#1894](https://github.com/Altinn/app-lib-dotnet/pull/1894))
- The OpenAPI document no longer lists a `dataGuid` path parameter on endpoints that create data. It also lists `instanceOwnerPartyId` as an optional integer query parameter for instance creation. ([Altinn/app-lib-dotnet#1863](https://github.com/Altinn/app-lib-dotnet/issues/1863))
- Validation messages with texts from the app backend, such as XSD errors, now show as text in the form instead of a raw key like `backend.xsd_validation`. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- File validation errors during upload are now in the user's language. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- The OpenAPI description of the data API lists its error responses, and shows that `POST .../data/type/{dataType}` returns `200`. The obsolete `POST .../data?dataType=` still returns `201`. ([#21166](https://github.com/Altinn/altinn-studio/pull/21166))
- `PUT .../process/next` no longer leaves the instance stuck in `processing` when it cannot work out the next task. The call answers `500` and leaves the process on the current task, so check for saved changes before retrying. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Apps whose `presentationFields` or `dataFields` in `applicationmetadata.json` point at empty form fields no longer save the instance to Storage on every process step when nothing changed. `DataHelper.GetUpdatedDataValues` no longer returns empty values for keys the instance does not have. ([#21285](https://github.com/Altinn/altinn-studio/pull/21285))
- Apps owned by `ttd` now act as `ttd`, not `digdir`, when they call Altinn as the service owner, so the `[org]` rules in `policy.xml` apply to them. A separate rule for `digdir` is no longer needed. ([#21474](https://github.com/Altinn/altinn-studio/pull/21474))
- The app's OpenAPI documentation for `PUT .../process/next` now describes the response it returns, including `processTasks`, `workflow` and the actions on `currentTask`, instead of a top-level `actions` that never appears. ([#21553](https://github.com/Altinn/altinn-studio/pull/21553))
- Delegated signing retries the step that failed when Access Management, Correspondence or Register is briefly unavailable, instead of leaving signees without signing rights or a notification. A retry does not notify anyone twice. ([#21182](https://github.com/Altinn/altinn-studio/pull/21182))

### Removed

- Breaking: Replace `IProcessTask.Start`, `End` and `Abandon` with `DefineStart`, `DefineEnd` and `DefineAbandon`. Register work with `PipelineBuilder.Stage` using methods that take `StageContext` instead of `ProcessTaskContext` and return `Task<StageResult>`. ([#21582](https://github.com/Altinn/altinn-studio/pull/21582))
- Breaking: `IPdfService.GenerateAndStorePdf` is removed. Call `GeneratePdf` with the instance, task ID and a language, then store the returned bytes using `IInstanceDataMutator.AddBinaryDataElement`. Use `ref-data-as-pdf` and `generatedFromTask` to preserve cleanup when the task restarts. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: the `PdfService.GenerateAndStorePdf` trace span is removed. Update queries, dashboards and alerts to use `PdfService.GeneratePdf` for PDF service tasks. ([Altinn/app-lib-dotnet#1659](https://github.com/Altinn/app-lib-dotnet/issues/1659))
- Breaking: Move `IOnProcessEndingHandler` and `IProcessEnd` logic to `IOnProcessEndedHandler`. Put blocking checks in the last task's `IOnTaskEndingHandler`, or in `IOnTaskAbandoningHandler` when rejection ends the process. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#iprocessend-er-erstattet-av-ionprocessendedhandler), [#21014](https://github.com/Altinn/altinn-studio/issues/21014))
- Breaking: Replace checks for `WorkflowFailureKind.AcquireConflict` or `acquireConflict` with `processNextState: "instanceChanged"` in `PUT .../process/next` responses. ([#21043](https://github.com/Altinn/altinn-studio/pull/21043))
- Breaking: `Altinn.App.Api.Models.AppProcessState` is removed. Use `Altinn.App.Core.Internal.Process.Elements.AppProcessState`, which the process endpoints return. ([#21553](https://github.com/Altinn/altinn-studio/pull/21553))
- Breaking: `PUT .../process/completeProcess` is removed. Call `PUT .../process/next` instead, for example to end a feedback task once your system has processed the submission. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#vi-har-fjernet-processcompleteprocess), [#21562](https://github.com/Altinn/altinn-studio/pull/21562))

## [9.0.0-preview.8] - 2026-10-14

### Changed

- Breaking: the app libraries target .NET 11 RC2, so update the SDK and runtime and retarget the app to `net11.0`. `studioctl app upgrade v9` retargets supported projects. ([#21108](https://github.com/Altinn/altinn-studio/pull/21108))
- Breaking: Update the workflow engine first or `Wait.IsFinalCheck` always returns `false`. ([#20999](https://github.com/Altinn/altinn-studio/pull/20999))
- Breaking: several app library methods no longer end in `Async`, for example `IAppOptionsProvider.GetAppOptions`, `IDataListProvider.GetDataList`, `IProcessExclusiveGateway.Filter` and `ISecretsClient.GetSecret`. `studioctl app upgrade v9` renames supported implementations and calls, and flags unresolved calls. ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))

### Fixed

- A service task that gives up when `Wait.IsFinalCheck` is `true` can no longer fail with the generic error for an exhausted wait budget instead of its own. In unit tests, set `IsFinalCheck` directly: a past `Deadline` no longer implies it. ([#20999](https://github.com/Altinn/altinn-studio/pull/20999))
- Pages and components listed in `excludeFromPdf` in a task's `Settings.json` are now left out of the PDF that a PDF service task creates for that task through `autoPdfTaskIds`. ([#21107](https://github.com/Altinn/altinn-studio/issues/21107))

### Removed

- Breaking: Replace `IPdfFormatter` and `pdf/format` with `excludeFromPdf` in the task's `Settings.json` or a custom PDF layout for conditional exclusions. `studioctl app upgrade v9` removes unused formatters and flags the rest. ([#19785](https://github.com/Altinn/altinn-studio/issues/19785))
- Breaking: Replace the obsolete two-parameter `LayoutEvaluator.RemoveHiddenDataAsync` and its blocking synchronous twin `LayoutEvaluator.RemoveHiddenData` with `await LayoutEvaluator.RemoveHiddenData(state, rowRemovalOption, evaluateRemoveWhenHidden: false)`. `studioctl app upgrade v9` rewrites asynchronous calls it can resolve and flags synchronous calls for manual migration. ([#19774](https://github.com/Altinn/altinn-studio/issues/19774))
- Breaking: Replace the obsolete three-parameter `IProcessExclusiveGateway.FilterAsync` with `Filter(outgoingFlows, instance, dataAccessor, processGatewayInformation)`, which no longer has a default. `studioctl app upgrade v9` updates supported implementations, but you must add `dataAccessor` to calls and overridable methods. ([#19782](https://github.com/Altinn/altinn-studio/issues/19782))

## [9.0.0-preview.7] - 2026-10-07

### Added

- While processing, `workflow.failedAttempts` counts consecutive failures of the current step scheduled for retry. `workflow.resumedAt` records the latest resume, and users see warnings for repeated failures. ([#20670](https://github.com/Altinn/altinn-studio/pull/20670))
- `StartupHelper.GetApplicationId(contentRootPath)` reads the app id from `config/applicationmetadata.json` in the given folder, so apps running outside their content root now register Swagger and telemetry with the right id. The parameterless overload still reads the working directory. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Custom process tasks can validate their configuration at app startup by implementing `IProcessTask.ValidateConfiguration`. The hook receives the BPMN task id, hosting environment and application metadata. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- The app logs a startup warning for each service task type it registers outside `Altinn.App.Core`, such as your own `IServiceTask` or the one `AddFiksArkiv()` adds, that no `<altinn:taskType>` in `config/process/process.bpmn` uses. ([#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- Breaking: Build error `ALTINNAPP1003` flags incorrect BPMN elements for built-in tasks and custom tasks with a constant `Type`. Use `<bpmn:serviceTask>` for service tasks and `<bpmn:task>` for other tasks. ([ALTINNAPP1003](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp1003/), [#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- PDF checks `ALTINNAPP1000` through `ALTINNAPP1002` now also run for `pdf` tasks incorrectly declared as `<bpmn:task>`. ([#20352](https://github.com/Altinn/altinn-studio/issues/20352))

### Changed

- Breaking: Invalid signing or payment settings prevent startup. For delegated signing, register exactly one matching signee provider and configure a correspondence resource for staging and production, either shared or environment-specific. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Breaking: Startup fails if `process.bpmn` is unreadable or a task has a blank or unknown `<altinn:taskType>` or the wrong BPMN element. Match the registered type exactly, including case. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832), [#20352](https://github.com/Altinn/altinn-studio/issues/20352))
- Breaking: A service task's type is matched exactly, including case, everywhere in the process engine. When several service tasks that implement the same interface (`IServiceTask` or `IPipelineServiceTask`) declare the same type, register the intended implementation last. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Breaking: `DataType.EnablePdfCreation` in application metadata is now nullable and marked obsolete. Remove code that reads or sets it and use PDF service tasks, which `studioctl app upgrade v9` creates from supported metadata. ([#19667](https://github.com/Altinn/altinn-studio/issues/19667))
- Breaking: App files resolve from the host's content root ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
  - fix invalid JSON in loaded `config/`, `models/`, `options/` and `ui/` resources and restore missing `config/applicationmetadata.json` to avoid startup failure
  - use case-sensitive resource IDs such as `ServiceModel` for `models/ServiceModel.schema.json`
- In `Development`, valid resource edits take effect without restarting. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Replace `EnabledFor` filters with `true` or `false` under `FeatureManagement` or startup fails. For `IFeatureManager`, add `Microsoft.FeatureManagement.AspNetCore` and call `AddFeatureManagement()`, or switch to `IFrontendFeatures.IsEnabled`. ([#20744](https://github.com/Altinn/altinn-studio/pull/20744))
- Breaking: Implement `IFrontendFeatures.GetDictionary()` in custom providers and use it in place of the obsolete `GetFrontendFeatures()`. ([#20744](https://github.com/Altinn/altinn-studio/pull/20744))
- Breaking: The `IAppResources` methods `GetModelJsonSchema`, `GetPrefillJson` and `GetXsdSchema` name their parameter `dataTypeId`. Only a call that passes the argument by its old name (`modelId:` or `dataModelName:`) needs to change, and `studioctl app upgrade v9` rewrites it. ([#20745](https://github.com/Altinn/altinn-studio/pull/20745))
- Breaking: App service classes such as `DataClient` and `Altinn.App.Core.Internal.Language.ApplicationLanguage` are now internal. Inject their interfaces (`IDataClient` and `IApplicationLanguage`) and review other references flagged by `studioctl app upgrade v9`. ([#20746](https://github.com/Altinn/altinn-studio/pull/20746), [#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: Implement or mock the new `IAppMetadata` properties `ApplicationMetadata`, `XacmlPolicy` and `ProcessDefinition`, treating shared metadata as read-only. `studioctl app upgrade v9` rewrites awaited calls to the obsolete getters. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: the `ApplicationMetadata.Client.*` and `ApplicationMetadata.Service.*` trace spans are gone. Repoint any dashboard or query that filters on them. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: `AppSettings.RequiredValidation`, `ExpressionValidation` and `RemoveHiddenData` now default to `true`. Apps that are not ready can set each key to `false` under `AppSettings` in `appsettings.json`. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#v9-sletter-data-i-skjulte-felt-som-standard), [#18684](https://github.com/Altinn/altinn-studio/issues/18684))
- Breaking: `IEventsClient.AddEvent` takes an optional `idempotencyKey` ahead of its cancellation token. An app passing the cancellation token positionally must pass it by name (`cancellationToken:`). ([#20584](https://github.com/Altinn/altinn-studio/pull/20584))
- The workflow that marks an instance as processing at the start of a process next is named `Process next: Mark instance as processing` instead of `Process next: acquire`. ([#20848](https://github.com/Altinn/altinn-studio/pull/20848))
- A party the user can only reach through a single delegated instance, for example to sign it, can no longer be chosen in party selection, but the instance can still be opened. Update localtest to run locally. ([#20637](https://github.com/Altinn/altinn-studio/issues/20637))
- Breaking: `GetPartyList` and `ValidateSelectedParty` on `IAuthorizationClient` and `IAuthorizationService` no longer take a `userId`, and always use the authenticated user. Remove the argument from your calls. ([#20637](https://github.com/Altinn/altinn-studio/issues/20637))

### Fixed

- The application metadata schema no longer reports `allowedContributors` on a data type as an unknown property, but reports `allowedContributers` instead, which the app still reads. `studioctl app upgrade v9` renames it unless both spellings exist on the same data type. ([#20846](https://github.com/Altinn/altinn-studio/pull/20846))
- An eFormidling task whose `<altinn:disabled>` is neither `true` nor `false` now stops startup with an error naming the field and the environment, instead of an unexplained parse failure. Leaving it out or blank still enables eFormidling. ([#20832](https://github.com/Altinn/altinn-studio/pull/20832))
- Retrying a workflow step no longer duplicates instance creation, task change or process completion events. ([#20584](https://github.com/Altinn/altinn-studio/pull/20584))
- PDFs from PDF, subform PDF, signing and payment tasks are now in the language the user selected in the app. Service tasks, process hooks and gateways get that language in `IInstanceDataAccessor.Language` too. ([#20910](https://github.com/Altinn/altinn-studio/pull/20910))
- Creating an instance no longer fails with an internal server error when the start event leads straight to an exclusive gateway with conditions. ([#20910](https://github.com/Altinn/altinn-studio/pull/20910))

### Removed

- Breaking: remove unused `AppSettings.BaseResourceFolderContainer` and `AppSettings.DefaultBootstrapUrl`. Neither was read by the app libraries. Delete them from any `appsettings.json` that still lists them. ([#18684](https://github.com/Altinn/altinn-studio/issues/18684))
- Breaking: Remove `AppSettings.AppBasePath`, custom paths such as `UiFolder` and related constants such as `JSON_SCHEMA_FILENAME`. Use the folder structure Studio creates under the host's content root. ([#20645](https://github.com/Altinn/altinn-studio/pull/20645))
- Breaking: remove the `POST .../process/start` endpoint. Instances are created with their process already started, so create them through the app's instantiation endpoints instead of starting a process on an instance created outside the app. ([#20903](https://github.com/Altinn/altinn-studio/pull/20903))

### Security

- Breaking: Workflow engine callbacks are only accepted for the commands and the acting user or system they were enqueued for. Let active transitions finish before upgrading or their next callback will fail. ([#20791](https://github.com/Altinn/altinn-studio/issues/20791))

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
- Fiks Arkiv messages now declare `arkivmelding.xml` and XML attachments as `text/xml` in the ASiC-E container's manifest. Check that the archive accepts `text/xml`. ([#20443](https://github.com/Altinn/altinn-studio/pull/20443))
- A `process/next` request now appears as two engine workflows: one to claim the instance, followed by a dependent workflow for the transition. Instantiation and process start keep their existing single workflow. ([#20407](https://github.com/Altinn/altinn-studio/pull/20407))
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
- Fiks Arkiv timestamps (`sendtDato`, `opprettetDato`) are written in UTC, and the date and year fields (`saksdato`, `dokumentetsDato`, `saksaar`, `journalaar`) follow the same instant, so a submission just after midnight Norwegian time is dated the previous day in UTC. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))
- Fiks Arkiv `dokumentobjekt` no longer carries a `systemID`. The value was the app's Fiks IO account id, the same on every shipment, so the archive assigns its own identifiers instead. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328))
- Breaking: Fiks Arkiv omits `variantformat` unless configured. To keep the previous value, set `variant.code` to `P` and `variant.description` to `Produksjonsformat`. ([#20328](https://github.com/Altinn/altinn-studio/pull/20328), [Altinn/app-lib-dotnet#1765](https://github.com/Altinn/app-lib-dotnet/pull/1765))

### Fixed

- Fiks IO subscriptions keep receiving messages when a replacement connection fails to open. ([#20446](https://github.com/Altinn/altinn-studio/pull/20446))
- The order of entries in `presentationFields` and `dataFields` no longer causes missing presentation texts or data values. Duplicate ID errors identify the file, collection, data type and both paths. ([#20351](https://github.com/Altinn/altinn-studio/pull/20351))
- Breaking: the signing metric `altinn_app_lib_singing_get_service_owner_party` is now spelled `altinn_app_lib_signing_get_service_owner_party`. Repoint any dashboard or alert matching the old name. ([#20335](https://github.com/Altinn/altinn-studio/pull/20335))
- Running an app locally no longer logs spurious Maskinporten errors at startup. ([#20338](https://github.com/Altinn/altinn-studio/pull/20338))

### Removed

- Breaking: Successful service tasks always advance. Replace `ServiceTaskResult.SuccessWithoutAutoAdvance()` or `ServiceTaskSuccessResult.AutoAdvanceProcess` with an idempotent send stage using `ServiceTaskContext.StepId`, then poll with `Defer` or wait for a mailbox reply. ([#20493](https://github.com/Altinn/altinn-studio/issues/20493))
- Breaking: `MaskinportenSettings` and `JwkWrapper` are internal. Use `IMaskinportenClient` for tokens ([#20048](https://github.com/Altinn/altinn-studio/issues/20048))
  - remove `ConfigureMaskinportenClient` and `WithMaskinportenConfig` calls
  - add scopes to the provisioned client or use `Altinn.ApiClients.Maskinporten` for a separate identity
- The "Go back" button on the failed service task screen is removed. Use "Try again" to retry processing and remove overrides for `service_task.back_button`. ([#20326](https://github.com/Altinn/altinn-studio/pull/20326))
- Breaking: When upgrading from v7, `studioctl app upgrade` replaces most `Altinn.App.Core.Interface` references with `Altinn.App.Core.Internal` equivalents, such as `IProfileClient` for `IProfile` and `IAltinnPartyClient` for `IRegister`. Manually replace flagged `ITaskEvents` uses with `Altinn.App.Core.Features.Process` lifecycle handlers. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: Replace `Altinn.App.Core.Internal.Texts.IText` and its `TextClient` implementation with `IAppResources.GetTexts(org, app, language)`. `studioctl app upgrade v9` rewrites common uses but leaves entire files containing custom `IText` implementations or explicit `TextClient` references for manual migration. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: remove `IDataClient.DeleteBinaryData`. Use `DeleteData` with `delay: false` instead. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: remove the two `IDataClient.UpdateBinaryData` overloads that took an `HttpRequest` and separate `org`/`app` strings. Use the overload that takes an `InstanceIdentifier`, content type, filename, `dataGuid` and a `Stream` instead. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: remove `IAppResources.GetApplication`, `GetApplicationXACMLPolicy` and `GetApplicationBPMNProcess`. Use `IAppMetadata.GetApplicationMetadata`, `GetApplicationXACMLPolicy` and `GetApplicationBPMNProcess` instead. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: remove `ValidationIssue.InstanceId`. Use the ID of the instance being validated. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))
- Breaking: remove the obsolete `GET .../process/next` endpoint. Since v8, use the actions returned by `GET .../process` and send the performed action to `PUT .../process/next` instead. ([#20178](https://github.com/Altinn/altinn-studio/pull/20178))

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
- eFormidling shipments now authenticate with a service owner token rather than the current user's. Status polling is unchanged and still needs no token at all. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Catch `PlatformHttpException` for unsuccessful HTTP responses from `IEFormidlingClient`. Replace `WebException` parsing with `StatusCode`, `Response.Content` and `Response.ContentTruncated`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: the Standard Business Document's `Arkivmelding` type is now `ArkivmeldingMetadata`, and the `DPF` type it refers to is now `Dpf`. The Noark type is unchanged and the property is still called `Arkivmelding`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: In `arkivmelding` initializers, use lists for `Mappe.Basisregistrering`, `Basisregistrering.Dokumentbeskrivelse`, `Basisregistrering.Korrespondansepart` and `Dokumentbeskrivelse.Dokumentobjekt`, even for single values. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: the status model's helper types are now nested inside `Statuses`: `Content` is `Statuses.Entry`, `Sort` is `Statuses.SortInfo`, and `Pageable` is `Statuses.PageInfo`. `Statuses` itself keeps its name, and the JSON on the wire is unchanged. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: If an enabled eFormidling task uses the default `IEFormidlingService`, set `EFormidlingClientSettings.BaseUrl` or the app will fail to start. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- The eFormidling client emits telemetry, like the app's other HTTP clients, and no longer logs whole response bodies at debug level. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: the eFormidling data models are `sealed` — the Noark 5 arkivmelding types, the Standard Business Document types, and `Statuses`. Use them directly or wrap them. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- On a platform `403`, workflow callbacks log the organization and service owner permissions to check in `config/authorization/policy.xml`. Look for `authorization.service_owner.denied` in traces. ([#20089](https://github.com/Altinn/altinn-studio/pull/20089))
- Breaking: Finish service task workflows before upgrading from preview.4. Pending steps fail permanently even with unchanged pipelines. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Stage IDs now depend on position. Remove names from `pipeline.Stage`, update dashboards for names like `ExecuteServiceTask: 0` and finish workflows before inserting, removing or reordering stages. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Use the builder passed to `Define` instead of constructing `ServiceTaskPipelineBuilder`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: Replace custom service task and reply handler result subclasses with factory calls such as `Success`, `Completed` or `FailedRetryable`. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: `IDataClient.GetBinaryData` now throws `PlatformHttpException` when the data element does not exist. If your app checked for `null`, catch `PlatformHttpException` and check for `HttpStatusCode.NotFound` instead. ([#19923](https://github.com/Altinn/altinn-studio/issues/19923))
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

- Dispose the streams you get from `IDataClient.GetBinaryData`, `IDataClient.GetBinaryDataStream` and `IPdfGeneratorClient.GeneratePdf` once you have finished reading them — each one holds an HTTP response open until it is disposed, and disposing the stream releases it. ([#19857](https://github.com/Altinn/altinn-studio/issues/19857))
- The eFormidling client reports an empty or malformed JSON response body as an error rather than returning null from `CreateMessage` or `GetMessageStatusById`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- The eFormidling task reports the integration point's explanation for rejected requests. The workflow engine retries timeouts, rate limits and server errors. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: `Basisregistrering.ArkivertDato` is now a `DateTime?`. Handle null when reading the date, since an unset date is now omitted. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Arkivmelding elements follow Noark 5 ordering and `journaldato` contains only the date. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- An eFormidling `BaseUrl` without a trailing slash no longer silently drops its last path segment from every request. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))

### Removed

- Breaking: Use the integration point's REST API for capabilities, conversations, subscriptions, bulk status checks and outgoing message searches. Replace the removed `IEFormidlingClient` methods and `Capabilities`, `Conversation` and `CreateSubscription` models. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Replace calls to `Altinn.EFormidlingClient.Extensions.HttpClientExtension` with `HttpClient.SendAsync` and set headers on the `HttpRequestMessage`. ([#19955](https://github.com/Altinn/altinn-studio/pull/19955))
- Breaking: Remove `WithResiliencePipeline` and `FiksIOConstants.UserDefinedResiliencePipelineId`. Direct `IFiksIOClient.SendMessage` calls need your own retry policy, while the workflow engine retries transient Fiks Arkiv failures. ([#17970](https://github.com/Altinn/altinn-studio/issues/17970))
- Breaking: remove the obsolete `Altinn.App.Core.Interface.IData` interface. Use `Altinn.App.Core.Internal.Data.IDataClient` instead. ([#19922](https://github.com/Altinn/altinn-studio/issues/19922))

## [9.0.0-preview.4] - 2026-08-11

### Added

- `ServiceTaskResult.Defer(delay, reason)` reruns the task after `delay` but fails permanently if the task modified instance data, so save changes in an earlier stage. `workflow.waitingReason` shows the reason, and the step fails when total waiting time exceeds `ProcessStepOptions.WaitBudget`. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- `ServiceTaskContext` exposes `Attempt` and `Wait` for retries and waits. Use `StepId` as the idempotency key for a single external call. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Save progress between service task stages with `IPipelineServiceTask.Define`, `Stage` and `Finally`. Renaming stages while workflows are active can permanently fail callbacks. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Add analyzer rule `ALTINNAPP0700` (error): a class implementing `IServiceTask` must not replace the sealed forwarding default of `IPipelineServiceTask.Define` — its `Execute` would silently never run. Implement `IPipelineServiceTask` directly instead. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Add `ServiceTaskContext.ExecutionReferenceTime`, the instant the workflow engine scheduled this step. Unlike `DateTimeOffset.Now` it is stable across retries. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Build error `ALTINNAPP0701` flags an incomplete `AddEFormidling()` registration. Add `.WithMetadata<T>()` or explicitly discard the result if you supply your own `IEFormidlingService`. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- While an eFormidling service task waits for delivery confirmation, process reads show the last reported status as the waiting reason. When polling ends, the instance records it as the `eFormidlingShipmentStatus` data value. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

### Changed

- Breaking: `studioctl app upgrade v9` replaces `AddEFormidlingServices` and `AddEFormidlingServices2` with `AddEFormidling().WithMetadata<T>()` and `WithReceivers<T>()` for custom receivers. It drops the configuration argument, so restore custom settings with `WithConfig(...)`. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- Breaking: eFormidling waits for delivery and fails on rejection or expiry after about two hours. Let waiting instances finish before upgrading, then remove feedback tasks flagged by `studioctl app upgrade v9` if they only wait for receipts. ([v9 migration guide](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#eformidling-og-fiks-arkiv-trenger-ikke-lenger-et-tilbakemeldingssteg), [#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Implement `IEFormidlingService.GetEFormidlingShipmentStatus` and accept `CancellationToken` on both methods. Return an `EFormidlingShipmentStatus` with `State` set to `Pending`, `Delivered` or `Failed`. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: To avoid startup failure, supply valid eFormidling settings, declare each shipment's data types and register the services required by enabled tasks. ([#19858](https://github.com/Altinn/altinn-studio/pull/19858))
- Breaking: `PlatformHttpException.Response` is now a `PlatformHttpResponse` ([#19795](https://github.com/Altinn/altinn-studio/issues/19795))
  - check `ContentTruncated` because `Content` stops at 16,384 characters
  - only `Authorization`, `Proxy-Authorization`, `Cookie` and `Set-Cookie` are redacted. Binary responses are summarized
  - `studioctl app upgrade v9` updates constructors, replaces `CreateAsync` with `Create` and flags unsupported calls
- Breaking: `ServiceTaskContext.WorkflowId` and `StepId` are required, non-nullable `Guid` values. A test constructing a context directly must supply both. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
- Breaking: Replace `Instance` with `IInstanceDataAccessor` in `IEFormidlingMetadata`, `IEFormidlingReceivers` and `IEFormidlingService.SendEFormidlingShipment`. Pass the task configuration to `SendEFormidlingShipment`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- Breaking: Update custom Fiks Arkiv implementations manually ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
  - in `IFiksArkivPayloadGenerator.GeneratePayload`, replace `Instance` with `executionReferenceTime` and `IInstanceDataAccessor`
  - implement `IFiksArkivPayloadGenerator.ValidateConfiguration`
  - accept the accessor in `GetArchiveDocumentMetadata` and `GetRecipient`
- Breaking: Update `IFiksArkivHost.GenerateAndSendMessage` to take the message type, sender reference, execution reference time and active `IInstanceDataMutator`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))
- The default Fiks Arkiv generator preserves archive dates across retries. Custom generators should derive dates from `executionReferenceTime`. ([#19762](https://github.com/Altinn/altinn-studio/pull/19762))

### Fixed

- Maskinporten now falls back to `Authority` for failed issuer lookups or empty `issuer` values without delaying each request by ten seconds. Cancelling a request no longer stops metadata refreshes. ([#19653](https://github.com/Altinn/altinn-studio/issues/19653))
- An eFormidling delivery confirmation no longer moves the process a second time. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))

### Removed

- Breaking: `DefaultEFormidlingService` is no longer public. Register your own `IEFormidlingService` to customize delivery. ([#19621](https://github.com/Altinn/altinn-studio/issues/19621))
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
- Breaking: `CorrespondencePayloadBase` no longer has an accessible parameterless constructor, and the payload types reject a null request or authentication method. Use `SendCorrespondencePayload` with a request or `GetCorrespondenceStatusPayload` with a correspondence ID, supplying a non-null authentication method. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: add the `MaskinportenTokenRequest` overloads to the `IMaskinportenClient` interface. Apps with a custom implementation must implement them. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Breaking: The app library now tags Maskinporten spans with `maskinporten.consumer_org`, `maskinporten.resource`, `maskinporten.systemuser_org` and `maskinporten.systemuser_external_ref` when those values are present in the request. Check your trace filters for these identifiers. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Breaking: Maskinporten scopes are now de-duplicated and ordered before use, and a request without any usable scope throws `ArgumentException` instead of being sent to Maskinporten. `UseMaskinportenAuthorization`/`UseMaskinportenAltinnAuthorization` validate at registration time rather than on first request. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- If supplied, Maskinporten `Resource` must be an absolute URI without a fragment. `MaskinportenSystemUser.ExternalRef` accepts up to 255 characters from `a–z`, `A–Z`, `0–9`, `øØæÆåÅ`, `_` and `-`. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Fixed

- Each Maskinporten token request and Altinn token exchange has a separate 30-second timeout. A cancellation from the caller now surfaces as `OperationCanceledException` rather than being wrapped as an authentication failure. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))
- Maskinporten debug logs no longer expose the grant assertion signature. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

### Removed

- Breaking: remove the `CorrespondenceAuthorisation` enum and the payload constructors taking it or a `Func<Task<JwtToken>>` and use `CorrespondenceAuthenticationMethod.Default()` or `.Custom(factory)`. The default requests `altinn:serviceowner`, `altinn:correspondence.write`, `altinn:serviceowner/instances.read` and `altinn:serviceowner/instances.write`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Remove obsolete correspondence fields ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - remove `Sender` from requests only. `GetCorrespondenceStatusResponse.Sender` remains available
  - remove `AllowSystemDeleteAfter` and `RequestedSendTime` from requests and responses
- Breaking: Replace `WithRecipientToOverride` and `WithCorrespondenceNotificationRecipients` ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
  - build recipients on `ICorrespondenceNotificationOverrideBuilder` with `WithOrganizationNumber`, `WithNationalIdentityNumber` or contact details
  - on `ICorrespondenceNotificationBuilder`, pass a builder to `WithRecipientOverride` or call `Build()` on each builder and pass the recipients to `WithRecipientOverrides`
- Breaking: Replace `CorrespondenceNotification.CustomNotificationRecipients` and `CorrespondenceNotificationRecipientWrapper` with `CorrespondenceNotification.CustomRecipients`. Registered contacts also receive notifications unless you set `OverrideRegisteredContactInformation` to `true`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Remove `CorrespondenceNotificationRecipient.IsReserved`, which the client never sent. Set `CorrespondenceRequest.IgnoreReservation` only to override recipients' reservations against digital communication. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: Pass a stream to `ICorrespondenceAttachmentBuilder.WithData`, wrapping byte arrays in a `MemoryStream`. Remove `CorrespondenceAttachment.DataLocationType` and `WithDataLocationType`. ([#19652](https://github.com/Altinn/altinn-studio/issues/19652))
- Breaking: remove the obsolete `UseMaskinportenAuthorisation` and `UseMaskinportenAltinnAuthorisation` extension methods. Use the `-ization` spellings instead. ([#19603](https://github.com/Altinn/altinn-studio/issues/19603))

## [9.0.0-preview.2] - 2026-07-01

### Added

- The workflow engine retries individual steps. Make process hooks and service tasks idempotent to avoid repeating external actions. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Add process hook interfaces `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, `IOnTaskAbandonHandler`, and `IOnProcessEndingHandler`. ([#16404](https://github.com/Altinn/altinn-studio/issues/16404))
- Breaking: `IAppResources` now has a `GetGlobalUiSettings()` method for reading `App/ui/Settings.json`. Custom implementations must implement it. ([#19123](https://github.com/Altinn/altinn-studio/pull/19123))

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

- Bundle the built app frontend in `Altinn.App.Api`. ([#18947](https://github.com/Altinn/altinn-studio/pull/18947))

### Changed

- Breaking: Keep `MaskinportenSettings` and the default `IMaskinportenClient` for Studio's provisioned client. Use separate settings and HTTP client registrations for custom credentials. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781))

### Removed

- Breaking: `EformidlingStatusCheckEventHandler` is gone and `EformidlingStatusCheckEventHandler2` is internal. Use `AddEFormidlingServices` or `AddEFormidlingServices2` instead of registering the handlers yourself. ([Altinn/app-lib-dotnet#1143](https://github.com/Altinn/app-lib-dotnet/issues/1143))
- Breaking: the `Altinn.ApiClients.Maskinporten` package is no longer a dependency of `Altinn.App.Core` and no longer reaches apps transitively. Apps that used it directly must add their own `<PackageReference Include="Altinn.ApiClients.Maskinporten" Version="…" />` to keep building. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781))
- Breaking: Remove `AddMaskinportenJwkTokenProvider` calls and replace `IMaskinportenTokenProvider`, `MaskinportenJwkTokenProvider` and `IX509CertificateProvider` with `IMaskinportenClient`. Register a JWK in Maskinporten if you used a certificate. ([#19781](https://github.com/Altinn/altinn-studio/issues/19781), [Altinn/app-lib-dotnet#1143](https://github.com/Altinn/app-lib-dotnet/issues/1143))
