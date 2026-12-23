---
name: studio-app-development
description: "Start here to change an Altinn Studio app: how the files under App/ connect through task IDs, data type IDs, text keys and bindings, how to tell a v8 app from a v9 app, and which skill covers each job."
---

The major version of `Altinn.App.Api` (or `Altinn.App.Api.Experimental`) in `App/App.csproj` is the app's version. The
skills cover v8 and v9. If the package comes through another package, an app with `App/ui/layout-sets.json` is v8.

## The IDs that connect the files

When you add, rename or remove an ID, search `App/` for it and change every file that uses it. The app shows few errors
for an ID that does not match.

| ID | Defined in `App/` | Used by |
| --- | --- | --- |
| Task ID | `config/process/process.bpmn` | the task of each data type, the UI folder, `urn:altinn:task` in `policy.xml`, `autoPdfTaskIds`, `taskId` in Summary2 |
| Data type ID | `dataTypes` in `config/applicationmetadata.json` | the file names in `models/`, the UI folder, task settings in `process.bpmn`, `FileUpload` component IDs, text variables |
| Field path, such as `person.firstName` | `models/<data type ID>.schema.json` | `dataModelBindings`, expressions, text variables, `prefill.json`, `validation.json`, C# |
| Text key | every `config/texts/resource.<lang>.json` | `textResourceBindings`, code lists, `validation.json`, `Settings.json`, C# |
| `optionsId` | `options/<optionsId>.json`, or a provider in C# | components |

## v8 and v9

| | v8 | v9 |
| --- | --- | --- |
| UI folder of a task | An entry in `ui/layout-sets.json` with the folder as `id`, and its `dataType` and `tasks` | `ui/<task ID>/`, with `defaultDataType` in its `Settings.json` |
| UI settings for all tasks | `uiSettings` in `ui/layout-sets.json` | `ui/Settings.json`, with the keys at the top level |
| Task of a data type | `"taskId": "Task_1"` | `"taskIds": ["Task_1"]`. The app cannot change the data in other tasks. |
| PDF and eFormidling | Service tasks. The older `enablePdfCreation` and `eFormidling` settings still work. | Service tasks only |
| Component names | `Header`, `OrganisationLookup`, `FileUploadWithTag` | `Heading`, `OrganizationLookup`, `FileUpload` |
| Binding and text keys of components | `add_button`, `save_button`, `person_lookup_ssn`, `person_lookup_name`, `organisation_lookup_orgnr` | `addButton`, `saveButton`, `ssn`, `fullName`, `orgnr` |
| Values that a component sends for its options | `"queryParameters": { "<parameter>": ["dataModel", "<path>"] }`, or the older `mapping` | `queryParameters` only |
| Custom CSS and JavaScript | `views/Home/Index.cshtml` | `wwwroot/custom-css/` and `wwwroot/custom-js/`. With an `Index.cshtml`, the app does not work. |
| `RuleHandler.js` | Runs, but write new logic as expressions | Does not run |
| `$schema` | `https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/...` | `https://altinn.studio/designer/app-dist/<Altinn.App.Api version>/schemas/json/...` |

Copy `$schema` from a file of the same kind in the app. For `prefill.json`, it is
`https://altinncdn.no/schemas/json/prefill/prefill.schema.v1.json` in both versions. An app with a file that breaks its
schema still builds, so when you are done, validate each JSON file that you changed against its `$schema`.

[What the upgrade to v9 changes](https://docs.altinn.studio/nb/altinn-studio/v9/new-in-v9/changes/)
