---
name: studio-layouts
description: "Pages and components in an app's UI: App/ui folders, Settings.json and page order, layout files and their $schema, component IDs, navigation, hidden pages, repeating groups, Summary2 and subforms."
---

## UI folders

A task that shows pages has a folder in `App/ui/` with `Settings.json` and `layouts/<page>.json`.

- v8: list the folder in `App/ui/layout-sets.json`: `{ "id": "form", "dataType": "model", "tasks": ["Task_1"] }`.
- v9: name the folder after the task ID, and set `"defaultDataType": "model"` at the top level of its `Settings.json`.
  Without it the app cannot show the pages.
- A custom receipt is the folder of the task `CustomReceipt`: `"tasks": ["CustomReceipt"]` in v8, and
  `App/ui/CustomReceipt/` in v9. Use the form's data type, because the app shows the standard receipt when the instance
  has no data of the type.

## Pages

- `pages.order` lists the pages that users see, in order. `pages.groups` replaces it, so never set both. The folder does
  not load if a listed page has no file.
- Leave a page that only the PDF shows, named in `pages.pdfLayoutName`, out of `pages.order`.
- Each page of a form with several pages has `NavigationButtons`. In v8, set `"showBackButton": true`, and add the texts
  `next` and `back` in every language.
- The last page of a data task has a `Button`, which submits. Without a `title` it shows no text.

## Components

- Take the properties and the keys in `textResourceBindings` and `dataModelBindings` from the layout schema of the app's
  version, not from memory or from an example for the other version. Its address is `$schema` in the layout file, and a
  type is `Comp<Type>External` under `definitions`.
- In v8, Studio writes `https://altinncdn.no/schemas/json/layout/layout.schema.v1.json` as `$schema`. That schema is
  old. Use `https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layout.schema.v1.json`.
- The ID of a `FileUpload` is the ID of the data type that it uploads to.
- An ID is unique in the folder, and matches `^[0-9a-zA-Z][0-9a-zA-Z-]*(-?[a-zA-Z]+|[a-zA-Z][0-9]+|-[0-9]{6,})$`.
  `navn2` matches, but `a1` and `navn-2` do not.
- The children of a container are on the same page as the container, and belong to only one container.
- A component in a `RepeatingGroup` binds the full path without an index: `Ansatte.Navn` in the group `Ansatte`.
- An `Input` with `formatting.number` needs `"decimalSeparator": ","` there if the number can have decimals. Without it,
  the app drops the comma: `900,50` becomes `90050`.
- In v8, a `Datepicker` for a field with `"format": "date"` needs `"timeStamp": false`. In v9, write its `format` as
  `dd.MM.yyyy`, because `DD.MM.YYYY` breaks the field.
- v9 deletes the data of a hidden component when the task ends. To keep it, set `"removeWhenHidden": false` on the
  component.

## Docs

- v8: [components](https://docs.altinn.studio/nb/altinn-studio/v8/reference/ux/components/),
  [navigation](https://docs.altinn.studio/nb/altinn-studio/v8/reference/ux/pages/navigation/),
  [Summary2](https://docs.altinn.studio/nb/altinn-studio/v8/reference/ux/components/summary2/),
  [subforms](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/subform/)
- v9: [components](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/components/),
  [navigation](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/sider/navigasjon/),
  [settings](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/ui-settings/),
  [subforms](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/subform/)
