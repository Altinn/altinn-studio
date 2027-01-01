---
name: altinn-studio-app-development
description: Build, change, run, and test Altinn Studio apps. Use for app configuration, data models, layouts, texts, process flows, authorization, backend logic, and local testing with studioctl and localtest.
---

# Develop Altinn Studio apps

Use `studioctl` as the entry point for local Altinn Studio app development. The installed command's help is authoritative;
inspect `studioctl --help` and the relevant `studioctl <command> --help` before relying on flags or behavior.

## App anatomy

An Altinn Studio app is a .NET ASP.NET Core application.
Since Altinn Studio is a low-code platform, lots of features/capabilities are built around configuration.
Most behavior lives in `App/`; the repository root holds the solution, container build, and deployment configuration:

```text
<app-root>/
|-- App/
|   |-- App.csproj                    Backend project and Altinn.App package versions
|   |-- Program.cs                    Service registration and app startup
|   |-- config/
|   |   |-- applicationmetadata.json App identity, data types, and allowed parties
|   |   |-- process/process.bpmn      Tasks, events, and transitions
|   |   |-- authorization/policy.xml  Authorization rules
|   |   `-- texts/resource.<lang>.json User-facing texts by language
|   |-- models/                       Data-model schemas and generated C# types
|   |-- ui/                           Layout sets, pages, components, and UI settings
|   |-- options/                      Static option lists, when present
|   |-- logic/, services/, Actions/   Custom backend behavior, when present
|   `-- wwwroot/                      App-specific static assets, when present
|-- deployment/                       Helm values and deployment configuration
|-- Dockerfile
`-- App.sln
```

The shape varies by app version and enabled features. Follow the identifiers that connect files:

- Task IDs in `config/process/process.bpmn` select the UI for each process task. Newer apps commonly use matching
  `ui/<task-id>/` directories; older apps map tasks through `ui/layout-sets.json`.
- Data-type IDs in `config/applicationmetadata.json` connect tasks, models, and UI settings. Layout components bind
  fields from the selected model.
- `ui/<layout-set>/Settings.json` defines page order and settings. Files in `layouts/` define pages and components.
- Text keys used by layouts, validation, or code resolve through `config/texts/resource.<lang>.json`. Keep supported
  languages aligned when changing user-facing text.
- `Program.cs` registers custom C# implementations. Apps usually group them under `logic/`, `services/`, or similar.

Read the closest `AGENTS.md`, then inspect the relevant slice of this graph.

## Get an app

You may be directed to an existing checkout, if not, use studioctl to checkout an app.
Relevant commands:

```sh
studioctl auth status --json
studioctl auth login
studioctl apps search --json "<query>"
studioctl app clone <org>/<repo> [destination]
```

Ask the user to log in if `auth status` reports no valid login. Search when no specific repository was given; select
from `apps[]` using `appId` or `cloneUrl`. `--env` accepts `prod`, `dev`, `staging`, or `local` and defaults to `prod`;
Altinn Studio platform developers may use `dev` or `staging`.

## Making changes

- Keep task IDs, data-type IDs, model bindings, page references, and text keys consistent across definitions and uses.
- Use the `$schema` declared by JSON files when present. Preserve the app's existing version and conventions instead
  of copying structures from a different template version.
- Treat generated models and schemas as one unit. Find the repository's generation path before editing output.
- Put backend behavior behind the Altinn.App extension points already used by the app and register implementations in
  `Program.cs`; follow the app's existing organization.

## Upgrading an app from v8 to v9

`studioctl app upgrade` selects one upgrade from the app directory. It moves v7 to v8 first, then frontend 3 to 4
if needed, then v8 to v9. Both backend upgrades replace experimental API and Core packages with the regular
packages for the new major version.

Preview with `studioctl app upgrade --dry-run --json --summary`. Even a preview can run project code during restore
and compilation. Sandbox untrusted apps. Omit `--dry-run` to apply the upgrade. Check `report.outcome` after each
run. A process exit of 0 includes `Manual` (JSON `exitCode` 3). Review `report.changes` for the files actually
applied and staged. Use `report.findings` for the codes, paths, lines and symbols behind each action or warning.
Address findings whose `stepId` appears in `report.blockedBy` first. If `report.retry` is true, fix the blockers
and repeat the explicit upgrade from `report.kind`, for example `studioctl app upgrade v9`. Omit `--summary`
for the full migration log.

Check that each converted handler is registered once per hook, in the original order. Verify that
`ShouldRunForTask` selects the intended tasks for each handler.

A retry runs the entire hook again. All handlers in the step share a `StepId`. Build each outbound call's
idempotency key from `StepId` and a stable name unique across handlers.

To reject a request before the workflow starts, put access checks in an authorization policy or
`IUserActionAuthorizer` and business validation in `ITaskValidator`. Throwing from a hook fails the workflow step.

The mutator saves after the hook returns. A failed step discards pending corrections. Persist them in a
successful write before submission. Consider removing a `try/catch` that only handled Storage save failures.

A PDF renders stored data. Verify that any masking is in effect when the PDF is rendered and that archiving
uses the resulting document. A change staged and reversed in one step never reaches the renderer.

Check each incoming path when the upgrade warns about a gateway after a PDF or eFormidling task.
If the upgrade found only one UI model, verify that it also works for tasks that lacked one.
Without `<altinn:connectedDataTypeId>`, a condition that reads form data without naming a data type can fail
after an automatic PDF or eFormidling task, or use a custom PDF folder’s default model. Set the gateway’s
model if one works for all paths. Otherwise name the data types in the conditions or split the gateway.

A process-ended handler runs after the process has ended. Validate user input before the final transition is
accepted. A permanent workflow failure does not let the user correct a submission.

When replacing a form with `ReplaceFormData`, check whether the app used the `DataElement` returned by
the v8 write. The mutator cannot provide updated metadata such as the new size before the step saves.

The upgrade leaves `IDataClient.UpdateBinaryData` calls in process hooks and service tasks for manual review.
Use `IInstanceDataMutator.UpdateBinaryDataElement` only when the filename and content type stay the same.

For navigation validation TODOs, keep the reported settings until you have reviewed the intended behavior. In v9,
explicit component settings take priority over page, task and app validation. Keep a component setting if its
validation is intended, or remove the reported forward setting to inherit validation again. Removing the reported
backward setting leaves backward navigation without that validation. Test both directions before deploying.
For `CustomButton`, the reported setting is `actions[index].validation`, for both client and server actions declared
in the layout. Removing it restores inherited validation, except for a `previousPage` client action, which then runs
without validation. The upgrade does not inspect actions returned by backend code.
An empty `show` list still checks errors configured to appear immediately. See the
[navigation validation upgrade guidance](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/#navigasjonskomponenter-bruker-egne-valideringsinnstillinger).

Where it can do so safely, the upgrade makes a signing task that lists the `sign` action require a signature where
nothing in its configuration did. It sets `minCount` to 1 on the signature data type, and `taskIds` to the task when
the data type has none. Its output names each task it changed, and gives a TODO for each task it left as it was, so
read the output to tell them apart. Keep a change, unless the developer says an instance is meant to leave the task
unsigned. When it set `taskIds`, the data type's `maxCount` applies in the task too, and a TODO asks you to check it:
raise `maxCount` if more people sign in the task than it allows. For a task with a signee provider the upgrade also
adds `runDefaultValidator`, which requires every signee to sign, and leaves a TODO to check the task. Ask the
developer whether a validator of the app's own lets the task end with fewer signatures; if so, set
`runDefaultValidator` to `false`, and do what the TODO says about `taskIds`: without the validator, `minCount` requires
a signature in the task only when the signature data type's `taskIds` list the task. The count applies in every task
that `taskIds` list, so list another task only when signatures are made in it and the same count is right there. If
the count is not right there, give the task a signature data type of its own.

A signing task that does not list `sign` gets a TODO and no `minCount`, since no one could then complete it. Ask the
developer whether anyone signs in the task. If not, a task type other than `signing` fits it. The upgrade may have
given such a task a signature data type of its own; keep it. Any other signing task TODO means the upgrade left
something as it was, and says why and what to change. Ask the developer whether a validator of the app's own requires
the signatures before you make the reported change.

Keep what the upgrade set on the data types of the signing task and in `policy.xml`: the v9 build requires it. These
settings keep the signatures and signee states to the app only together with a policy that grants their action to the
service owner and to no one else. That is the default, and always right for `actionRequiredToWrite`: the app reads and
writes that data as the service owner, and users still see who has signed through the signing components. The stored
data holds national identity numbers. An app that hands the stored data itself to users on purpose, such as an
`AttachmentList` that names the signature data type or code of the app's own that reads it for the user, needs a
separate action in `actionRequiredToRead`, granted to those users and the service owner. That choice is the
developer's, so ask instead of picking. If a TODO says a rule can grant an action of those data types to others than
the app owner, it also says whether the data types require the action to read, to write or both. For an action they
require to write, give the data types an action of their own in `actionRequiredToWrite`, and grant that action in
`policy.xml` to the service owner only, since the upgrade has not checked an action you choose. For an action they
require to read, ask the developer first whether those users are to read the stored data: if so, the read action stays
separate from the write action and granted to those users and the service owner only, and if not, it gets an action of
its own in the same way. If a TODO says the upgrade could not grant the action to the service owner, grant it in
`policy.xml`.

Maskinporten needs deliberate handling. A v9 app has **one** Maskinporten identity and never configures its own
credentials: it reads whatever the platform provisions for it. Deployed, that is the client Studio provisions. On a
local run studioctl is the platform, and it cannot yet hand over the credentials Studio issues - so to test against a
real external API you supply a client for studioctl to provision in their place, with
`studioctl app maskinporten set`. That is a gap in the local harness, not a second identity for the app.
Calls to Altinn APIs as the service owner need no client locally, since localtest issues the token. That covers
`AuthenticationMethod.ServiceOwner()`, and after `9.0.0-preview.12` also `UseMaskinportenAltinnAuthorization` and
`GetAltinnExchangedToken`. Localtest issues only plain service owner tokens, so on those two, a request with a consumer
org, a resource or a system user throws `NotSupportedException` in a local run.

The consequence that matters is about scopes. Maskinporten grants scopes per client registration, and the client a
local run uses is not the registration the deployed app uses. So a scope selected in Studio is not thereby available
locally, and a scope on your local client is not thereby available once deployed. The same scopes have to be in place
in both spots.

When the upgrade reports Maskinporten configuration:

1. **Record the scopes before deleting anything.** The upgrade prints a scope list with the evidence for each entry,
   including the `Scope` value read out of the sections it is telling you to delete. Once the section is gone, that
   record is gone.
2. **For the deployed app**, select those scopes in Studio under App settings, "Velg scopes fra Maskinporten". This
   requires an Ansattporten sign-in on behalf of the organization that owns the app, and takes effect the next time
   the app is built and deployed - so do it _before_ deploying, or the deployed app fails on its first token request.
3. **For local runs**, supply a client with `studioctl app maskinporten set` and make sure that client already has
   the same scopes in Maskinporten. `studioctl doctor` reports whether one is stored for the detected app.
4. **Do not reintroduce credentials into `appsettings.json`.** v9 does not read them from there in any environment.
   A section that configures the external `Altinn.ApiClients.Maskinporten` package is the exception and is still read
   by that package.

Do not add the `altinn:serviceowner` scopes anywhere on the app's behalf: Studio adds them to the provisioned
credentials automatically when a v9 app is built, and a local run does not need them.

## Run and test

From the app root:

```sh
studioctl env up
studioctl env status --json
studioctl run --detach --json
studioctl app ps --json
```

For investigating failures, use `studioctl app logs` and `studioctl env logs`.
`studioctl doctor` can be used if there are problems with `studioctl` (or there are missing capabilities).

If local hostnames do not resolve, inspect `studioctl env hosts status`. `studioctl env hosts add` changes the system
hosts file, so explain that effect before running it with the host's normal privilege mechanism.

To see the app's traces, metrics and logs, start the environment with `studioctl env up --monitoring`. While it runs,
`studioctl run` and `studioctl app env` send the app's telemetry there, and Grafana at
`http://local.altinn.cloud:8000/grafana/` shows it.

Open the `url` from the `run` result; `logPath` identifies its log file. `app ps` reports status in `running` and
`apps[]`, but does not return the app URL. Localtest's root page, the `url` in `studioctl env status --json`
(`http://local.altinn.cloud:8000` unless `env up --port` chose another), contains the login form, not the app.

### Test changes to Altinn Studio itself

This is mostly for internal Altinn Studio/platform developers, not service owner app developers.
Mostly used within the `Altinn/altinn-studio` monorepo.
Useful when testing changes to e.g. localtest, pdf3, frontend, workflow-engine-app or other
Altinn Studio platform components.

- `STUDIOCTL_INTERNAL_DEV=true studioctl env up` builds supported LocalTest/runtime service images from the current
  monorepo checkout.
- `studioctl env up --dev-workflow-engine` routes the workflow-engine component to a host process, normally at
  `http://localhost:9090`.
- `studioctl run --dev-frontend` serves frontend assets from the current monorepo checkout while the app frontend
  development server is running.

## Stop

```sh
studioctl app stop
studioctl env down
```

Do not reset state, remove credentials, delete files, or broadly terminate processes unless requested and precisely
targeted.
