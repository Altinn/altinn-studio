---
name: studio-app-settings
description: "App-wide settings in applicationmetadata.json and appsettings*.json: data types and their limits, party types, onEntry, stateless apps and anonymous access, auto-delete, message box, copying, secrets, file scanning and events."
---

## applicationmetadata.json

- The app's name is `title` here and the text `appName` in every `resource.<lang>.json`. Change both.
- `partyTypesAllowed` limits who can have an instance: `person`, `organisation`, `subUnit` and `bankruptcyEstate`. If
  all are `false`, all are allowed. The policy gives the rights.
- An attachment is a data type without `appLogic`, bound to its task, with `allowedContentTypes`, `maxSize` in
  megabytes, and `minCount` and `maxCount`, where `0` is no limit. Its ID is the ID of the `FileUpload` component.
- A file whose type is not in `allowedContentTypes` fails validation, also when the list has `application/octet-stream`.
  Only an empty list allows every type.
- `actionRequiredToRead` and `actionRequiredToWrite` name an action that the user needs in addition to `read` or
  `write`.
- `autoDeleteOnProcessEnd: true` deletes the instance when the process ends. Do not combine it with
  `preventInstanceDeletionForDays`.
- `onEntry.show` names the UI folder of a stateless start page. The page's data type has no task.
- The app does not enforce `disallowUserInstantiation` in TT02 or locally, only in production.

## appsettings.json

- Everyone who opens the app can read `FrontEndSettings`. In v8, start each name in it with a lower-case letter.
- A secret goes in the organization's Azure Key Vault, never in the repository.
  - v8: the secrets page has the changes in `Program.cs` and `deployment/values.yaml`.
  - v9: the secret `Section--Key` is the setting `Section:Key` in `IConfiguration`, without code in `Program.cs`. The
    app gets the secrets whose names start with `<app>--`, such as `<app>--Section--Key`. List the others in
    `deployment/app.yaml`, as below. The secrets page is out of date: `AddAzureKeyVaultAsConfigProvider` and
    `ISecretsClient` are gone.
- v9: remove `GeneralSettings:HostName`, `AppSettings:EnableEFormidling`, `AppSettings:EnforceDataTypeTaskId` and
  `MaskinportenSettings` where you find them. The platform sets the host name and the Maskinporten client.

```yaml
apiVersion: altinn.studio/v1
kind: App
spec:
  secrets:
    names: [Section--Key]
```

## Docs

- [All properties of applicationmetadata.json](https://docs.altinn.studio/nb/api/models/app-metadata/)
- v8: [start](https://docs.altinn.studio/nb/altinn-studio/v8/reference/configuration/startup/),
  [stateless](https://docs.altinn.studio/nb/altinn-studio/v8/reference/configuration/stateless/),
  [settings](https://docs.altinn.studio/nb/altinn-studio/v8/reference/configuration/settings/),
  [secrets](https://docs.altinn.studio/nb/altinn-studio/v8/reference/configuration/secrets/)
- v9: [start](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/startup/),
  [stateless](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/stateless/),
  [settings](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/settings/)
